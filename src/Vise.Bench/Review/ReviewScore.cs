using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Vise.Bench.Review;

/// <summary>The totals of one label and provider.</summary>
public sealed record ScoreTotals(string Label, string Provider, int Found, int Total, int Flagged, int Clean, int Extras, double Usd);

/// <summary>
/// Scores runs of the reviewer bench: for every label folder, its <c>out-&lt;entry&gt;-&lt;provider&gt;.txt</c> files
/// (a review's summary lines) against the entries - which must-finds a finding's line matched, what else the review
/// raised, whether right work was flagged, and what it cost. A hit is a hint printed with its finding, for a reader to check.
/// </summary>
public static partial class ReviewScore
{
    private const RegexOptions Blind = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static (string Text, IReadOnlyList<ScoreTotals> Totals) Score(
        string root, IReadOnlyList<string> labels, IReadOnlyList<BenchEntry> entries, string? onlyProvider = null, bool show = false)
    {
        var text = new StringBuilder();
        var totals = new List<ScoreTotals>();
        foreach (var label in labels)
        {
            var folder = Path.Combine(root, label);
            if (!Directory.Exists(folder))
            {
                text.Append(CultureInfo.InvariantCulture, $"{label}: no such run folder {folder}\n");
                continue;
            }

            // The provider is what follows a known entry's name: any provider name works.
            var files = Directory.GetFiles(folder).Select(Path.GetFileName).ToList();
            var providers = files.SelectMany(f => entries
                    .Where(e => f!.StartsWith($"out-{e.Name}-", StringComparison.Ordinal) && f.EndsWith(".txt", StringComparison.Ordinal))
                    .Select(e => f![$"out-{e.Name}-".Length..^".txt".Length]))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            foreach (var provider in providers)
            {
                if (onlyProvider is not null && provider != onlyProvider)
                {
                    continue;
                }

                totals.Add(ScoreOne(folder, label, provider, entries, show, text));
            }
        }

        return (text.ToString(), totals);
    }

    private static ScoreTotals ScoreOne(string folder, string label, string provider, IReadOnlyList<BenchEntry> entries, bool show, StringBuilder text)
    {
        int found = 0, total = 0, flagged = 0, clean = 0, extras = 0;
        long wall = 0, steps = 0, calls = 0, tokensIn = 0, tokensOut = 0;
        var usd = 0.0;
        var rows = new List<string>();
        foreach (var e in entries)
        {
            var path = Path.Combine(folder, $"out-{e.Name}-{provider}.txt");
            if (!File.Exists(path))
            {
                rows.Add($"  {Pad(e.Name)} (no output)");
                continue;
            }

            // Text with universal line ends; a byte order mark stays a character, as for a UTF-8 reader that keeps it.
            var output = Encoding.UTF8.GetString(File.ReadAllBytes(path)).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            var verdict = Verdict().Match(output);
            if (!verdict.Success || verdict.Groups[1].Value == "error")
            {
                // No review came back: the entry is not scored at all.
                var why = ErrorWhy().Match(output);
                rows.Add($"  {Pad(e.Name)} NO REVIEW{(why.Success ? ": " + Cut(why.Groups[1].Value, 150) : "")}");
                continue;
            }

            var findings = Findings().Matches(output).Select(m => new Finding(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value)).ToList();
            wall += Number(Wall(), output);
            steps += Number(Steps(), output);
            calls += Number(Calls(), output);
            tokensIn += Number(TokensIn(), output);
            tokensOut += Number(TokensOut(), output);
            var money = Usd().Match(output);
            usd += money.Success ? double.Parse(money.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            var pack = Pack().Match(output);
            var note = pack.Success ? $" pack {pack.Groups[1].Value}" + (pack.Groups[2].Success ? $"/{pack.Groups[2].Value} unanswered" : "") : "";

            if (e.Clean)
            {
                clean++;
                var alarm = new Regex(e.FalseAlarm ?? ".", Blind);
                var alarms = findings.Where(f => alarm.IsMatch(f.Rest)).ToList();
                flagged += alarms.Count > 0 ? 1 : 0;
                rows.Add($"  {Pad(e.Name)} clean: {(alarms.Count > 0 ? "FLAGGED" : "ok")} ({findings.Count} finding(s)){note}");
                rows.AddRange((show ? findings : alarms).Select(f => $"      {f.Number} ({f.Class}) {Cut(f.Rest, 230)}"));
                continue;
            }

            var hits = new List<(MustFind Must, Finding? Hit)>();
            foreach (var must in e.Must)
            {
                total++;
                var pattern = new Regex(must.Pattern, Blind);
                var hit = findings.FirstOrDefault(f => pattern.IsMatch(f.Rest));
                found += hit is null ? 0 : 1;
                hits.Add((must, hit));
            }

            var others = findings.Where(f => hits.All(h => !ReferenceEquals(f, h.Hit))).ToList();
            extras += others.Count;
            foreach (var (must, hit) in hits)
            {
                rows.Add($"  {Pad(e.Name)} {(hit is null ? "missed" : "FOUND ")} ({must.Class}) {Cut(must.What, 70)}{note}");
                if (hit is not null)
                {
                    rows.Add($"      {hit.Number} ({hit.Class}) {Cut(hit.Rest, 230)}");
                }
            }

            if (show)
            {
                rows.AddRange(others.Select(f => $"      + {f.Number} ({f.Class}) {Cut(f.Rest, 230)}"));
            }
        }

        text.Append(string.Create(CultureInfo.InvariantCulture,
            $"== {label} / {provider}: must-find {found} of {total}; clean flagged {flagged} of {clean}; other findings {extras}; "
            + $"wall {wall} s, steps {steps}, tool calls {calls}, tokens in/out {tokensIn / 1000}k/{tokensOut / 1000}k"))
            .Append(usd != 0 ? string.Create(CultureInfo.InvariantCulture, $", USD {usd:F2}") : "").Append('\n');
        text.Append(string.Join('\n', rows)).Append('\n');

        return new ScoreTotals(label, provider, found, total, flagged, clean, extras, usd);
    }

    private sealed record Finding(string Number, string Class, string Rest);

    private static long Number(Regex pattern, string text) =>
        pattern.Match(text) is { Success: true } m ? long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;

    private static string Pad(string name) => name.PadRight(16);

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..length];

    [GeneratedRegex(@"^  (?:OPEN )?FINDING (\d+) \(class (\w)\) (.+)$", RegexOptions.Multiline)]
    private static partial Regex Findings();

    [GeneratedRegex(@"^REVIEW: (\S+)", RegexOptions.Multiline)]
    private static partial Regex Verdict();

    [GeneratedRegex(@"^REVIEW: error - (.+)$", RegexOptions.Multiline)]
    private static partial Regex ErrorWhy();

    [GeneratedRegex(@"^REVIEW COST: wall (\d+) s", RegexOptions.Multiline)]
    private static partial Regex Wall();

    [GeneratedRegex(@"^REVIEW COST: .*?steps (\d+)", RegexOptions.Multiline)]
    private static partial Regex Steps();

    [GeneratedRegex(@"^REVIEW READ: .*?: (\d+) tool call", RegexOptions.Multiline)]
    private static partial Regex Calls();

    [GeneratedRegex(@"tokens in/cache/out (\d+)/", RegexOptions.Multiline)]
    private static partial Regex TokensIn();

    [GeneratedRegex(@"tokens in/cache/out \d+/\d+/(\d+)", RegexOptions.Multiline)]
    private static partial Regex TokensOut();

    [GeneratedRegex(@"USD ([\d.]+)", RegexOptions.Multiline)]
    private static partial Regex Usd();

    [GeneratedRegex(@"pack (\d+) item\(s\)(?:, (\d+) unanswered)?")]
    private static partial Regex Pack();
}
