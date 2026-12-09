using System.Text;

namespace Vise.Review;

/// <summary>What the reviewer is given: the diff, the existing tests the work changed, the pack, and the findings still open.</summary>
public static class ReviewTask
{
    /// <summary>A diff larger than this is not quoted: the reviewer reads it with the changes tool.</summary>
    public const int MaxDiffChars = 60_000;

    /// <param name="notes">What the pack left out: said once, not numbered, nothing to answer.</param>
    /// <param name="outOfScope">Optional slice boundaries extracted from the brief (never the task or author intent).</param>
    public static string Build(
        string diff, IReadOnlyList<string> changedTests, IReadOnlyList<string> pack, IReadOnlyList<ReviewFinding> open,
        IReadOnlyList<string>? notes = null, string? outOfScope = null)
    {
        var text = new StringBuilder("# The work\n\n");
        // A fence longer than any run of backticks in the diff: a changed Markdown file cannot close it early.
        var fence = new string('`', Math.Max(3, LongestRun(diff, '`') + 1));
        text.Append(diff.Length <= MaxDiffChars
            ? $"Its complete diff against the base (shown in full below; do not call changes unless you need a single file's diff again):\n\n{fence}diff\n{diff.TrimEnd()}\n{fence}\n"
            : $"Its diff against the base has {diff.Length} characters; read it with changes, file by file.\n");

        text.Append("\n# Existing tests the work changed\n\n");
        text.Append(changedTests.Count == 0 ? "None.\n" : string.Concat(changedTests.Select(t => $"- {t}\n")));

        if (!string.IsNullOrWhiteSpace(outOfScope))
        {
            text.Append("\n# Out of scope for this slice\n\n")
                .Append("The brief explicitly excludes these items from this slice (or protects them with do-not-touch). "
                    + "Do not raise a finding (class c or d included) asking to implement or extend them on untouched paths "
                    + "that behave as on the base; record such a path as minor in SCENARIOS if you trace it. "
                    + "Still report any defect or regression the diff itself introduces.\n\n")
                .Append(outOfScope.TrimEnd())
                .Append('\n');
        }

        if (pack.Count > 0)
        {
            text.Append("\n# Facts the harness collected\n\n");
            for (var i = 0; i < pack.Count; i++)
            {
                text.Append('P').Append(i + 1).Append(": ").Append(pack[i]).Append('\n');
            }
        }

        if (notes is { Count: > 0 })
        {
            text.Append(pack.Count > 0 ? "" : "\n# Facts the harness collected\n\nNone it could show.\n");
            foreach (var note in notes)
            {
                text.Append("Note: ").Append(note).Append('\n');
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

    /// <summary>Follow-up prompt for round 2+ when continuing the same blind review conversation: only the delta since the prior round.</summary>
    public static string BuildFollowUp(
        int round, string deltaDiff, IReadOnlyList<string> changedTestsInDelta, IReadOnlyList<string> newPack,
        IReadOnlyList<ReviewFinding> open, IReadOnlyList<string>? notes = null)
    {
        var text = new StringBuilder($"# Round {round}: delta since your previous review\n\n");
        text.Append("The author revised the work after your previous review above. Files not listed in this delta did not change since "
            + "your last round; you do not need to re-read them or re-check unchanged scenarios. Focus on ruling on each open finding "
            + "and checking whether the new edits introduce any defect or regression. Still give the full reply form (`REVIEW`, `RULING` "
            + "for each open finding, any new `FINDING`, and `SCENARIOS` rows for the rulings and new edits).\n\n");

        if (string.IsNullOrWhiteSpace(deltaDiff))
        {
            text.Append("The author made no file changes since your previous review.\n");
        }
        else if (deltaDiff.Length <= MaxDiffChars)
        {
            var fence = new string('`', Math.Max(3, LongestRun(deltaDiff, '`') + 1));
            text.Append($"Delta diff (round {round - 1} -> round {round}; shown in full below):\n\n{fence}diff\n{deltaDiff.TrimEnd()}\n{fence}\n");
        }
        else
        {
            text.Append($"The delta diff since round {round - 1} has {deltaDiff.Length} characters; read the updated work with changes, file by file.\n");
        }

        if (changedTestsInDelta.Count > 0)
        {
            text.Append("\n# Existing tests changed in this delta\n\n");
            text.Append(string.Concat(changedTestsInDelta.Select(t => $"- {t}\n")));
        }

        if (newPack.Count > 0)
        {
            text.Append("\n# New facts the harness collected for this delta\n\n");
            for (var i = 0; i < newPack.Count; i++)
            {
                text.Append('P').Append(i + 1).Append(": ").Append(newPack[i]).Append('\n');
            }
        }
        else
        {
            text.Append("\n# New facts the harness collected for this delta\n\nNone (no PACK section required).\n");
        }

        if (notes is { Count: > 0 })
        {
            foreach (var note in notes)
            {
                text.Append("Note: ").Append(note).Append('\n');
            }
        }

        if (open.Count > 0)
        {
            text.Append("\n# Findings of the round before\n\nRule on each with a RULING line before anything else.\n\n");
            foreach (var f in open)
            {
                text.Append(Describe(f)).Append('\n');
            }
        }

        return text.ToString();
    }

    private static int LongestRun(string text, char c)
    {
        int longest = 0, run = 0;
        foreach (var ch in text)
        {
            run = ch == c ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    public static string Describe(ReviewFinding f) =>
        $"FINDING {f.Id}\nCLASS: {f.Class}\nWHERE: {f.Where}\nWHAT: {f.What}\nSCENARIO: {f.Scenario}\nEVIDENCE: {f.Evidence}\n";
}
