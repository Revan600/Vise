using System.Text;
using System.Text.RegularExpressions;
using Vise.Abstractions.Agent;
using Vise.Abstractions.Work;
using Vise.Config.Project;
using Vise.Tools.Files;

namespace Vise.Testing.Gates;

/// <summary>
/// Existing test expectations encode the project's intent: an assertion the work removed or changed, or a test it turned
/// off, must be justified in the report under <c>TESTS CHANGED:</c>, naming the file; otherwise the agent restores it or
/// explains it. An assertion turned into its opposite is sent back once even when explained (again only when the work
/// inverts one it had not): it is the strongest form of fitting a test to the code.
/// </summary>
public sealed partial class TestChangesGate(IWorkChanges work, TestConfig tests) : IDoneGate
{
    public const string Section = "TESTS CHANGED:";
    private const int MaxLinesShown = 40;
    private const int MaxLineChars = 160;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private readonly Func<string, bool>[] files = [.. tests.Files.Select(Glob.Matcher)];
    private readonly Regex assertion = new(tests.AssertionPattern, RegexOptions.CultureInvariant, RegexTimeout);
    private readonly Regex skip = new(tests.SkipPattern, RegexOptions.CultureInvariant, RegexTimeout);
    private readonly (Regex A, Regex B)[] opposites =
    [
        .. tests.OppositePairs.Where(p => p.Count == 2)
            .Select(p => (new Regex(p[0], RegexOptions.CultureInvariant, RegexTimeout), new Regex(p[1], RegexOptions.CultureInvariant, RegexTimeout))),
    ];

    private readonly HashSet<string> flipsSentBack = new(StringComparer.Ordinal);

    public string Name => "test-changes";

    public Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken)
    {
        var section = SectionOf(report);
        var unexplained = new List<string>();
        var flips = new List<string>();
        foreach (var (path, content) in work.PendingChanges())
        {
            if (!files.Any(f => f(path)) || work.BaseContent(path) is not { } before)
            {
                continue;
            }

            var change = Compare(path, Lines(before), content is null ? [] : Lines(content));
            flips.AddRange(change.Flips);
            if (!Names(section, path))
            {
                unexplained.AddRange(change.Lost.Select(l => $"{path}: {Cut(l)}"));
                unexplained.AddRange(change.Skips.Select(l => $"{path}: turns a test off: {Cut(l)}"));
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

        if (flips.Any(f => !flipsSentBack.Contains(f)))
        {
            flipsSentBack.UnionWith(flips);
            return Task.FromResult(GateVerdict.Refuse(
                $"Your work inverts {flips.Count} existing assertion(s): they now expect the opposite of what they expected at the base:\n  "
                + string.Join("\n  ", flips.Take(MaxLinesShown)) + "\n"
                + "An inverted expectation is the strongest form of fitting a test to the code. For each one: if neither the brief nor a cause you "
                + "found (with its source) says the old expectation is the bug, restore it and fix the code instead, or report STATUS: blocked "
                + $"with the conflict. For each you keep, quote that sentence of the brief or that source under {Section} Then report again."));
        }

        return Task.FromResult(GateVerdict.Pass(flips.Count > 0 ? "inverted assertions explained after being sent back" : "no unexplained change to existing tests"));
    }

    private sealed record Change(List<string> Lost, List<string> Skips, List<string> Flips);

    // Assertions are compared as multisets of trimmed lines: a duplicate removed is a change even if one copy stays.
    private Change Compare(string path, string[] before, string[] after)
    {
        var lost = Without(before.Where(l => assertion.IsMatch(l)), after.Where(l => assertion.IsMatch(l)));
        var gained = Without(after.Where(l => assertion.IsMatch(l)), before.Where(l => assertion.IsMatch(l)));
        var skips = Without(after.Where(l => skip.IsMatch(l)), before.Where(l => skip.IsMatch(l)));
        var flips = new List<string>();
        var paired = new HashSet<int>();
        foreach (var old in lost)
        {
            for (var i = 0; i < gained.Count; i++)
            {
                if (!paired.Contains(i) && Flipped(old, gained[i]) is { } how)
                {
                    paired.Add(i);
                    flips.Add($"{path}: FLIPPED ({how}) `{Cut(old)}` -> `{Cut(gained[i])}`");
                    break;
                }
            }
        }

        flips.AddRange(BoundFlips(path, before, after, lost, [.. gained.Where((_, i) => !paired.Contains(i))]));
        return new Change(lost, skips, flips);
    }

    /// <summary>The opposite pair a changed assertion trades, or null; both lines must name mostly the same identifiers.</summary>
    private string? Flipped(string oldLine, string newLine)
    {
        // The pair's own words are what changed: Null(x) -> NotNull(x) names the same x.
        var a = Identifiers(WithoutPairs(oldLine));
        var b = Identifiers(WithoutPairs(newLine));
        if (a.Count == 0 || b.Count == 0 || a.Intersect(b).Count() * 5 < Math.Max(a.Count, b.Count) * 3)
        {
            return null;
        }

        foreach (var (x, y) in opposites)
        {
            foreach (var (from, to) in new[] { (x, y), (y, x) })
            {
                if (from.Count(oldLine) > from.Count(newLine) && to.Count(newLine) > to.Count(oldLine))
                {
                    return $"{Plain(from)} -> {Plain(to)}";
                }
            }
        }

        return null;
    }

    private string WithoutPairs(string line)
    {
        foreach (var (x, y) in opposites)
        {
            line = y.Replace(x.Replace(line, " "), " ");
        }

        return line;
    }

    // A rewritten test can turn an expectation around under new names: a bound on a number lost one way and gained the other.
    // Of the gained lines bounding the number the other way, the one about the same value: most names in common, then one
    // not paired yet (`hungryShare > 0.5` and `arrowShare > 0.5` each belong to their own old `< 0.5`).
    private static List<string> BoundFlips(string path, string[] before, string[] after, List<string> lost, List<string> gained)
    {
        var baseBounds = before.SelectMany(Bounds).ToList();
        var workBounds = after.SelectMany(Bounds).ToList();
        var used = new HashSet<string>(StringComparer.Ordinal);
        var flips = new List<string>();
        foreach (var old in lost)
        {
            foreach (var (up, number) in Bounds(old).Distinct())
            {
                if (workBounds.Count(b => b == (up, number)) >= baseBounds.Count(b => b == (up, number)))
                {
                    continue;
                }

                var turned = gained.Where(g => Bounds(g).Contains((!up, number)))
                    .OrderByDescending(g => SharedNames(old, g)).ThenBy(used.Contains).FirstOrDefault();
                if (turned is not null)
                {
                    used.Add(turned);
                    flips.Add($"{path}: FLIPPED (bound {number}: {(up ? "above" : "below")} -> {(up ? "below" : "above")}) `{Cut(old)}` -> `{Cut(turned)}`");
                }
            }
        }

        return flips;
    }

    // Names of one line found in the other, a renamed one starting alike (hungryPetShare -> hungryShare) included.
    private static int SharedNames(string a, string b)
    {
        var names = Identifiers(a);
        return Identifiers(b).Count(n => names.Any(o => o == n || (o.Length >= 5 && n.Length >= 5 && o[..5] == n[..5])));
    }

    // Each "x > 0.5" or "x <= 3": whether it bounds from above-or-equal (up) and the number.
    private static IEnumerable<(bool Up, string Number)> Bounds(string line) =>
        BoundPattern().Matches(line).Select(m => (m.Groups[1].Value.StartsWith('>'), m.Groups[2].Value));

    // Names outside string literals: an assertion's message is free text and is often rewritten with it.
    private static HashSet<string> Identifiers(string line) =>
        [.. IdentifierPattern().Matches(StringLiteral().Replace(line, "\"\"")).Select(m => m.Value)
            .Where(w => w is not ("true" or "false" or "True" or "False" or "assert" or "Assert" or "not"))];

    private static List<string> Without(IEnumerable<string> lines, IEnumerable<string> minus)
    {
        var left = minus.GroupBy(l => l, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var line in lines)
        {
            if (left.TryGetValue(line, out var n) && n > 0)
            {
                left[line] = n - 1;
            }
            else
            {
                result.Add(line);
            }
        }

        return result;
    }

    private static string[] Lines(byte[] content) => [.. TextFiles.Lines(TextFiles.Decode(content)).Select(l => l.Trim()).Where(l => l.Length > 0)];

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

    // The pattern as the words it matches: no lookarounds, anchors or escapes.
    private static string Plain(Regex pattern) =>
        Lookaround().Replace(pattern.ToString(), "").Replace(@"\b", "", StringComparison.Ordinal).Replace(@"\(", "(", StringComparison.Ordinal)
            .Replace(@"\.", ".", StringComparison.Ordinal).Replace(@"\s+", " ", StringComparison.Ordinal).Trim();

    private static string Cut(string line) => line.Length <= MaxLineChars ? line : line[..MaxLineChars] + "...";

    [GeneratedRegex(@"\s(>=|<=|>|<)\s*(-?\d+(?:\.\d+)?)[dDfFmM]?\b")]
    private static partial Regex BoundPattern();

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex(@"\$?@?""(?:[^""\\]|\\.)*""")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"\(\?<?[=!][^)]*\)")]
    private static partial Regex Lookaround();

    [GeneratedRegex(@"^[A-Z][A-Z ]{2,}:", RegexOptions.Multiline)]
    private static partial Regex NextField();
}
