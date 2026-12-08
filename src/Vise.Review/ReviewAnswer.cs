using System.Globalization;
using System.Text.RegularExpressions;

namespace Vise.Review;

/// <summary>One defect the reviewer names: where, what, the scenario that makes it happen and what it read.</summary>
public sealed record ReviewFinding(int Id, string Class, string Where, string What, string Scenario, string Evidence, string Verdict);

/// <summary>The reviewer's ruling on a finding of an earlier round, after the work changed.</summary>
public sealed record ReviewRuling(int Id, string Decision, string Reason);

/// <summary>
/// The reviewer's final reply, read into its parts and checked for form. A finding without a place, a scenario or
/// evidence, or one the reviewer only suspects, never reaches the author: the problems go back to the reviewer instead.
/// <code>
/// REVIEW: green | findings
/// RULING 2: FIXED | OPEN | WITHDRAWN - reason with path:line      (later rounds: one per finding still open)
/// FINDING 3
/// CLASS: a..i
/// WHERE: path:line
/// WHAT: the defect in one sentence
/// SCENARIO: input or state -> wrong behaviour
/// EVIDENCE: path:line - what it shows; ...
/// VERDICT: CONFIRMED
/// SCENARIOS:
/// S1: situation | base: ... | work: ... | right (source) / WRONG - FINDING 3 / minor - why
/// PACK:
/// P1: ok - what was read and why it is right      (or)  P1: FINDING 3
/// </code>
/// </summary>
public static partial class ReviewAnswer
{
    public sealed record Parsed(
        string Verdict, IReadOnlyList<ReviewFinding> Findings, IReadOnlyList<ReviewRuling> Rulings, IReadOnlyList<string> Scenarios,
        IReadOnlyList<string> Pack, IReadOnlyList<string> Problems)
    {
        /// <summary>Green only when nothing is confirmed now and no earlier finding stays open.</summary>
        public bool Green => Findings.Count == 0 && Rulings.All(r => r.Decision != "OPEN");
    }

    private static readonly string[] Fields = ["CLASS", "WHERE", "WHAT", "SCENARIO", "EVIDENCE", "VERDICT"];

    /// <param name="mustRule">Ids of the findings still open before this round: each needs a RULING.</param>
    /// <param name="fileLines">Line count of a workspace path, or null when there is no such file (checks WHERE).</param>
    /// <param name="packItems">How many pack items the task gave: each needs an answer.</param>
    public static Parsed Parse(string text, IReadOnlyCollection<int> mustRule, Func<string, int?> fileLines, int packItems = 0)
    {
        var problems = new List<string>();
        var findings = new List<ReviewFinding>();
        var rulings = new List<ReviewRuling>();
        var scenarios = new List<string>();
        var pack = new List<string>();
        var verdict = "";
        Dictionary<string, string>? current = null;
        var currentId = 0;
        string? field = null;
        var section = Section.None;

        void Close()
        {
            if (current is null)
            {
                return;
            }

            findings.Add(Finding(currentId, current, fileLines, problems));
            current = null;
            field = null;
        }

        foreach (var line in text.Replace("\r", "", StringComparison.Ordinal).Split('\n').Select(Plain))
        {
            if (ReviewLine().Match(line) is { Success: true } review)
            {
                Close();
                section = Section.None;
                verdict = review.Groups[1].Value.ToLowerInvariant();
                continue;
            }

            if (RulingLine().Match(line) is { Success: true } ruling)
            {
                Close();
                section = Section.Ruling;
                rulings.Add(new ReviewRuling(Number(ruling.Groups[1].Value), ruling.Groups[2].Value.ToUpperInvariant(), ruling.Groups[3].Value.Trim()));
                continue;
            }

            if (FindingLine().Match(line) is { Success: true } head)
            {
                Close();
                section = Section.None;
                current = new Dictionary<string, string>(StringComparer.Ordinal);
                currentId = Number(head.Groups[1].Value);
                // "FINDING 3: the total skips the bulk rule": the title stands for WHAT until a WHAT line comes.
                if (head.Groups[2].Value.Trim() is { Length: > 0 } title)
                {
                    current["WHAT"] = title;
                }

                continue;
            }

            if (SectionLine().Match(line) is { Success: true } named)
            {
                Close();
                section = named.Groups[1].Value.Equals("PACK", StringComparison.OrdinalIgnoreCase) ? Section.Pack : Section.Scenarios;
                var rest = named.Groups[2].Value.Trim();
                if (rest.Length > 0 && !rest.Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    (section == Section.Pack ? pack : scenarios).Add(rest);
                }

                continue;
            }

            if (current is not null)
            {
                if (FieldLine().Match(line) is { Success: true } value)
                {
                    field = value.Groups[1].Value.ToUpperInvariant();
                    current[field] = value.Groups[2].Value;
                }
                else if (field is not null && line.Trim().Length > 0)
                {
                    current[field] += "\n" + line.Trim();
                }

                continue;
            }

            if (line.Trim().Length == 0)
            {
                continue;
            }

            switch (section)
            {
                case Section.Pack:
                    pack.Add(line.Trim());
                    break;
                case Section.Scenarios:
                    scenarios.Add(line.Trim());
                    break;
                case Section.Ruling:
                    // A ruling's reason may run on to the next lines.
                    rulings[^1] = rulings[^1] with { Reason = (rulings[^1].Reason + " " + line.Trim()).Trim() };
                    break;
            }
        }

        Close();
        CheckWhole(verdict, findings, rulings, scenarios, pack, mustRule, packItems, problems);
        return new Parsed(verdict, findings, rulings, scenarios, pack, problems);
    }

    private enum Section
    {
        None,
        Ruling,
        Scenarios,
        Pack,
    }

    private static ReviewFinding Finding(int id, Dictionary<string, string> f, Func<string, int?> fileLines, List<string> problems)
    {
        foreach (var name in Fields)
        {
            if (!f.TryGetValue(name, out var v) || v.Trim().Length == 0)
            {
                problems.Add($"FINDING {id}: no {name}: line");
            }
        }

        var cls = f.GetValueOrDefault("CLASS", "").Trim().ToLowerInvariant();
        if (cls.Length > 0 && !ClassLetter().IsMatch(cls))
        {
            problems.Add($"FINDING {id}: CLASS is one letter a-i, not '{Cut(cls, 30)}'");
        }

        var where = f.GetValueOrDefault("WHERE", "").Trim().Trim('`');
        var at = Place().Match(where);
        if (where.Length > 0 && !at.Success)
        {
            problems.Add($"FINDING {id}: WHERE is path:line of the workspace, not '{Cut(where, 80)}'");
        }

        if (at.Success)
        {
            var path = at.Groups[1].Value.Replace('\\', '/');
            var count = fileLines(path);
            if (count is null)
            {
                problems.Add($"FINDING {id}: WHERE names {path}, which is not a file of the workspace");
            }
            else if (Number(at.Groups[2].Value) is var line && (line < 1 || line > count))
            {
                problems.Add($"FINDING {id}: WHERE names line {at.Groups[2].Value} of {path}, which has lines 1 to {count}");
            }
        }

        var scenario = f.GetValueOrDefault("SCENARIO", "");
        if (scenario.Trim().Length > 0 && !scenario.Contains("->", StringComparison.Ordinal))
        {
            problems.Add($"FINDING {id}: SCENARIO has the form 'input or state -> wrong behaviour'");
        }

        var evidence = f.GetValueOrDefault("EVIDENCE", "");
        var places = 0;
        var missingFiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match cited in EvidencePlace().Matches(evidence))
        {
            var (path, line) = (cited.Groups[1].Value.Replace('\\', '/'), Number(cited.Groups[2].Value));
            var lines = fileLines(path);
            // "order.total:0" or "10:30" is no place; a name with a folder that is no file is one made up.
            if (lines is null && !path.Contains('/', StringComparison.Ordinal))
            {
                continue;
            }

            places++;
            if (lines is null)
            {
                if (missingFiles.Add(path))
                {
                    problems.Add($"FINDING {id}: EVIDENCE names {path}, which is not a file of the workspace");
                }
            }
            else if (line < 1 || line > lines)
            {
                problems.Add($"FINDING {id}: EVIDENCE names line {line} of {path}, which has lines 1 to {lines}");
            }
        }

        if (evidence.Trim().Length > 0 && places == 0)
        {
            problems.Add($"FINDING {id}: EVIDENCE names no path:line you read");
        }

        var verdict = f.GetValueOrDefault("VERDICT", "").Trim().ToUpperInvariant();
        if (verdict.StartsWith("PLAUSIBLE", StringComparison.Ordinal))
        {
            problems.Add($"FINDING {id}: PLAUSIBLE is not an answer. Read the code path now: if it happens, make it CONFIRMED with the lines; if it does not, remove the finding and say what you saw in a SCENARIOS row");
        }
        else if (verdict.Length > 0 && !verdict.StartsWith("CONFIRMED", StringComparison.Ordinal))
        {
            problems.Add($"FINDING {id}: VERDICT is CONFIRMED (or the finding is removed)");
        }

        return new ReviewFinding(id, cls.Length > 0 ? cls[..1] : "", where, f.GetValueOrDefault("WHAT", "").Trim(), scenario.Trim(), evidence.Trim(),
            verdict.StartsWith("CONFIRMED", StringComparison.Ordinal) ? "CONFIRMED" : verdict);
    }

    private static void CheckWhole(
        string verdict, List<ReviewFinding> findings, List<ReviewRuling> rulings, List<string> scenarios, List<string> pack,
        IReadOnlyCollection<int> mustRule, int packItems, List<string> problems)
    {
        if (verdict.Length == 0)
        {
            problems.Add("no line 'REVIEW: green' or 'REVIEW: findings'");
        }

        foreach (var duplicate in findings.GroupBy(f => f.Id).Where(g => g.Count() > 1))
        {
            problems.Add($"FINDING {duplicate.Key} appears {duplicate.Count()} times: number each finding once");
        }

        foreach (var duplicate in rulings.GroupBy(r => r.Id).Where(g => g.Count() > 1))
        {
            problems.Add($"RULING {duplicate.Key} appears {duplicate.Count()} times: rule on each finding once");
        }

        foreach (var id in mustRule.Where(id => rulings.All(r => r.Id != id)))
        {
            problems.Add($"no 'RULING {id}: FIXED | OPEN | WITHDRAWN - reason' for finding {id} of the round before");
        }

        foreach (var r in rulings.Where(r => !mustRule.Contains(r.Id)))
        {
            problems.Add($"RULING {r.Id}: there is no open finding {r.Id}");
        }

        foreach (var r in rulings.Where(r => r.Reason.Length < 12))
        {
            problems.Add($"RULING {r.Id}: say why, with path:line");
        }

        foreach (var f in findings.Where(f => mustRule.Contains(f.Id)))
        {
            problems.Add($"FINDING {f.Id}: that number is a finding of the round before; rule on it with RULING {f.Id}, and give a new finding a new number");
        }

        var open = findings.Count > 0 || rulings.Any(r => r.Decision == "OPEN");
        if (verdict == "green" && open)
        {
            problems.Add("'REVIEW: green' with a finding or an OPEN ruling below it: the first line is 'REVIEW: findings' then");
        }

        if (verdict == "findings" && !open)
        {
            problems.Add("'REVIEW: findings' with no FINDING and no OPEN ruling: the first line is 'REVIEW: green' then");
        }

        if (verdict.Length > 0 && !scenarios.Any(s => ScenarioRow().IsMatch(s)))
        {
            problems.Add("no SCENARIOS rows: one row 'S<n>: <live situation> | base: ... | work: ... | right (source path:line) / WRONG - FINDING <n> / minor - why' for each live situation you traced; a review without them is not taken");
        }

        foreach (var f in findings.Where(f => !scenarios.Any(s => Regex.IsMatch(s, $@"FINDING\s+{f.Id}\b", RegexOptions.IgnoreCase))))
        {
            problems.Add($"FINDING {f.Id}: no SCENARIOS row ends in 'WRONG - FINDING {f.Id}'");
        }

        for (var item = 1; item <= packItems; item++)
        {
            if (!pack.Any(p => p.StartsWith($"P{item}:", StringComparison.OrdinalIgnoreCase)))
            {
                problems.Add($"PACK: no answer to P{item}: 'P{item}: ok - what you read, path:line, and why it is right' or 'P{item}: FINDING <n>'");
            }
        }
    }

    // Markdown the models put around the keywords: "**FINDING 1**", "### FINDING 1", "- CLASS: b", "`WHERE`: x".
    private static string Plain(string line) => MarkdownNoise().Replace(line.Replace("**", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal), "").TrimEnd();

    // A number past int is no line of any file: it fails the checks instead of the parse.
    private static int Number(string digits) =>
        int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;

    private static string Cut(string s, int n) => s.Length <= n ? s : s[..n] + "...";

    [GeneratedRegex(@"^REVIEW:\s*(green|findings)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ReviewLine();

    [GeneratedRegex(@"^RULING\s+(\d+)\s*:\s*(FIXED|OPEN|WITHDRAWN)\b\s*[-:]?\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex RulingLine();

    [GeneratedRegex(@"^FINDING\s+(\d+)\b\s*[:.\-]?\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex FindingLine();

    [GeneratedRegex(@"^(SCENARIOS|PACK)\s*:(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex SectionLine();

    [GeneratedRegex(@"^(CLASS|WHERE|WHAT|SCENARIO|EVIDENCE|VERDICT)\s*:\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex FieldLine();

    [GeneratedRegex(@"^[a-i]\b")]
    private static partial Regex ClassLetter();

    [GeneratedRegex(@"^([^\s:]+):(\d+)")]
    private static partial Regex Place();

    // A path with or without an extension, either slash; not the host and port of a URL.
    [GeneratedRegex(@"(?<![\w./\\:-])([\w.\\/-]*\w):(\d+)")]
    private static partial Regex EvidencePlace();

    [GeneratedRegex(@"^S\d+\s*:")]
    private static partial Regex ScenarioRow();

    [GeneratedRegex(@"^[\s#>*-]+")]
    private static partial Regex MarkdownNoise();
}
