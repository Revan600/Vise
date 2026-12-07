using System.Text;
using System.Text.RegularExpressions;
using Vise.Abstractions.Agent;
using Vise.Abstractions.Work;
using Vise.Config.Project;

namespace Vise.Testing.Gates;

/// <summary>
/// Existing test expectations encode the project's intent: an assertion the work removed or changed, or a test it turned
/// off, must be justified in the report under <c>TESTS CHANGED:</c>, naming the file; otherwise the agent restores it or
/// explains it. An assertion turned into its opposite is sent back once even when explained (again only when the work
/// inverts one it had not), unless the agent was told of it when its change made it: it is the strongest form of fitting
/// a test to the code, and the agent must weigh it once.
/// </summary>
public sealed partial class TestChangesGate(AssertionChanges assertions) : IDoneGate
{
    public const string GateName = "test-changes";
    public const string Section = "TESTS CHANGED:";
    private const int MaxLinesShown = 40;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private readonly HashSet<string> flipsSentBack = new(StringComparer.Ordinal);

    public TestChangesGate(IWorkChanges work, TestConfig tests)
        : this(new AssertionChanges(work, tests))
    {
    }

    public string Name => GateName;

    public Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken)
    {
        var section = SectionOf(report);
        var unexplained = new List<string>();
        var flips = new List<string>();
        foreach (var change in assertions.InWork())
        {
            flips.AddRange(change.Flips);
            if (!Names(section, change.Path))
            {
                unexplained.AddRange(change.Lost.Select(l => $"{change.Path}: {AssertionChanges.Cut(l)}"));
                unexplained.AddRange(change.Skips.Select(l => $"{change.Path}: turns a test off: {AssertionChanges.Cut(l)}"));
            }
        }

        if (unexplained.Count > 0)
        {
            var text = new StringBuilder("Your work removes or changes assertions of existing tests, or turns tests off:\n");
            foreach (var line in unexplained.Take(MaxLinesShown))
            {
                text.Append("  ").Append(line).Append('\n');
            }

            text.Append($"Restore each one, or, when the old expectation itself is the bug, keep the change and explain it in your report under {Section} ")
                .Append("naming the file, the old and new expectation, and why the old one is wrong. Then report done again.");
            return Task.FromResult(GateVerdict.Refuse(text.ToString()));
        }

        if (flips.Any(f => !flipsSentBack.Contains(f) && !assertions.Told(f)))
        {
            flipsSentBack.UnionWith(flips);
            return Task.FromResult(GateVerdict.Refuse(
                $"Your work inverts {flips.Count} existing assertion(s): they now expect the opposite of what they expected at the base:\n  "
                + string.Join("\n  ", flips.Take(MaxLinesShown)) + "\n"
                + "An inverted expectation is the strongest form of fitting a test to the code. For each one: if neither the brief nor a cause you "
                + "found (with its source) says the old expectation is the bug, restore it and fix the code instead, or report STATUS: blocked "
                + $"with the conflict. For each you keep, quote that sentence of the brief or that source under {Section} Then report again."));
        }

        return Task.FromResult(GateVerdict.Pass(flips.Count > 0 ? "inverted assertions explained after the agent was told of them" : "no unexplained change to existing tests"));
    }

    // The section runs to the next field of the report (NOTES:, SUMMARY:) or its end.
    private static string SectionOf(string report)
    {
        var at = report.IndexOf(Section, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
        {
            return "";
        }

        var rest = report[(at + Section.Length)..];
        return NextField().Match(rest) is { Success: true } next ? rest[..next.Index] : rest;
    }

    // The path as a name of its own: "tests/a.cs" is not named by "tests/a.cs.orig" or "old-tests/a.cs".
    private static bool Names(string section, string path) =>
        Regex.IsMatch(section, $@"(?<![\w./-]){Regex.Escape(path)}(?![\w/-]|\.\w)", RegexOptions.CultureInvariant, RegexTimeout);

    [GeneratedRegex(@"^[A-Z][A-Z ]{2,}:", RegexOptions.Multiline)]
    private static partial Regex NextField();
}
