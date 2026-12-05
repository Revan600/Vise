using System.Text;
using System.Text.RegularExpressions;
using Vise.Abstractions.Agent;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Testing.Gates;

/// <summary>
/// Existing test expectations encode the project's intent: an assertion the work removed or changed must be justified in
/// the report under <c>TESTS CHANGED:</c>, naming the file; otherwise the agent restores it or explains it.
/// </summary>
public sealed class TestChangesGate(IWorkChanges work, IReadOnlyList<string> testFileGlobs, string assertionPattern) : IDoneGate
{
    public const string Section = "TESTS CHANGED:";
    private const int MaxLinesShown = 40;

    private readonly Regex[] globs = [.. testFileGlobs.Select(Glob.ToRegex)];
    private readonly Regex assertion = new(assertionPattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public string Name => "test-changes";

    public Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken)
    {
        var unexplained = new List<(string File, string Line)>();
        var section = report.Contains(Section, StringComparison.OrdinalIgnoreCase) ? report[report.IndexOf(Section, StringComparison.OrdinalIgnoreCase)..] : "";
        foreach (var (path, content) in work.PendingChanges())
        {
            if (!globs.Any(g => g.IsMatch(path)) || work.BaseContent(path) is not { } before)
            {
                continue;
            }

            var after = content is null ? [] : TextFiles.Lines(TextFiles.Decode(content)).Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
            var lost = TextFiles.Lines(TextFiles.Decode(before)).Select(l => l.Trim()).Where(l => assertion.IsMatch(l) && !after.Contains(l));
            if (!section.Contains(path, StringComparison.Ordinal))
            {
                unexplained.AddRange(lost.Select(l => (path, l)));
            }
        }

        if (unexplained.Count == 0)
        {
            return Task.FromResult(GateVerdict.Pass("no unexplained change to existing assertions"));
        }

        var text = new StringBuilder("Your work removes or changes assertions of existing tests:\n");
        foreach (var (file, line) in unexplained.Take(MaxLinesShown))
        {
            text.Append("  ").Append(file).Append(": ").Append(line).Append('\n');
        }

        text.Append($"Restore each one, or, when the old expectation itself is the bug, keep the change and explain it in your report under {Section} ")
            .Append("naming the file, the old and new expectation, and why the old one is wrong. Then report done again.");
        return Task.FromResult(GateVerdict.Refuse(text.ToString()));
    }
}
