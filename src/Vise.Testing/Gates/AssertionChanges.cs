using System.Text.RegularExpressions;
using Vise.Abstractions.Work;
using Vise.Config.Project;
using Vise.Tools.Files;

namespace Vise.Testing.Gates;

/// <summary>
/// How the work changed the assertions of existing tests: the ones it lost, the tests it turned off, and the expectations
/// it turned into their opposite. An inversion is told to the agent when a change makes it (<see cref="NewFlips"/>), so it
/// weighs the inversion before it builds on it, not only when it reports done.
/// </summary>
public sealed partial class AssertionChanges(IWorkChanges work, TestConfig tests)
{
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

    private readonly HashSet<string> told = new(StringComparer.Ordinal);

    // The last comparison of each test file, kept while both base and working content stay the same.
    private readonly Dictionary<string, (byte[] Before, byte[]? Content, Change Change)> compared = new(StringComparer.Ordinal);

    /// <param name="Path">The test file.</param>
    /// <param name="Lost">Assertions of the base the work no longer has.</param>
    /// <param name="Skips">Lines that turn a test off, new in the work.</param>
    /// <param name="Flips">Assertions turned into their opposite, each as one line: the file, how, the old and the new.</param>
    public sealed record Change(string Path, IReadOnlyList<string> Lost, IReadOnlyList<string> Skips, IReadOnlyList<string> Flips);

    /// <summary>Each test file the work changed that the base has, compared with its base.</summary>
    public IReadOnlyList<Change> InWork()
    {
        var changes = new List<Change>();
        foreach (var (path, content) in work.PendingChanges())
        {
            if (files.Any(f => f(path)) && work.BaseContent(path) is { } before)
            {
                changes.Add(Of(path, before, content));
            }
        }

        return changes;
    }

    /// <summary>The inversions in the work the agent has not been told of yet; from now on they count as told.</summary>
    public IReadOnlyList<string> NewFlips()
    {
        var fresh = InWork().SelectMany(c => c.Flips).Where(f => !told.Contains(f)).ToList();
        told.UnionWith(fresh);
        return fresh;
    }

    /// <summary>Whether the agent was told of this inversion when its change made it.</summary>
    public bool Told(string flip) => told.Contains(flip);

    private Change Of(string path, byte[] before, byte[]? content)
    {
        if (compared.TryGetValue(path, out var last) && Same(last.Before, before) && Same(last.Content, content))
        {
            return last.Change;
        }

        var change = Compare(path, Lines(before), content is null ? [] : Lines(content));
        compared[path] = (before, content, change);
        return change;
    }

    private static bool Same(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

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
        return new Change(path, lost, skips, flips);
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

    // The pattern as the words it matches: no lookarounds, anchors or escapes.
    private static string Plain(Regex pattern) =>
        Lookaround().Replace(pattern.ToString(), "").Replace(@"\b", "", StringComparison.Ordinal).Replace(@"\(", "(", StringComparison.Ordinal)
            .Replace(@"\.", ".", StringComparison.Ordinal).Replace(@"\s+", " ", StringComparison.Ordinal).Trim();

    public static string Cut(string line) => line.Length <= MaxLineChars ? line : line[..MaxLineChars] + "...";

    [GeneratedRegex(@"\s(>=|<=|>|<)\s*(-?\d+(?:\.\d+)?)[dDfFmM]?\b")]
    private static partial Regex BoundPattern();

    [GeneratedRegex(@"[A-Za-z_]\w*")]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex(@"\$?@?""(?:[^""\\]|\\.)*""")]
    private static partial Regex StringLiteral();

    [GeneratedRegex(@"\(\?<?[=!][^)]*\)")]
    private static partial Regex Lookaround();
}
