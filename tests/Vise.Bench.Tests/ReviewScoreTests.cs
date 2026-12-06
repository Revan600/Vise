using Vise.Bench;
using Vise.Bench.Review;

namespace Vise.Bench.Tests;

public sealed class ReviewScoreTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("vise-score-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static readonly BenchEntry[] Entries =
    [
        new("bound", "b1", "w1", [new MustFind("b", "ten loses the discount", @"discount\.py:(7|8)")], false, null),
        new("twin", "b2", "w2", [new MustFind("c", "the copy keeps the old rule", "invoice"), new MustFind("e", "the cache", "cache")], false, null),
        new("rename", "b3", "w3", [], true, "order"),
        new("broken", "b4", "w4", [new MustFind("a", "anything", ".")], false, null),
        new("absent", "b5", "w5", [new MustFind("a", "anything", ".")], false, null),
    ];

    private void Out(string label, string entry, string provider, string text)
    {
        Directory.CreateDirectory(Path.Combine(root, label));
        File.WriteAllText(Path.Combine(root, label, $"out-{entry}-{provider}.txt"), text);
    }

    [Fact]
    public void Hits_misses_extras_flags_and_reviews_that_never_came_are_counted_apart()
    {
        Out("one", "bound", "p", ReviewOutput.Write("p", null, [new BenchFinding(1, "b", "shop/discount.py:8", "eleven pays full price")], 1,
            Stats(steps: 4, tools: 3, wallMs: 12_000), 0.01));
        Out("one", "twin", "p", ReviewOutput.Write("p", null,
            [new BenchFinding(1, "c", "store/invoice.py:5", "the copy keeps >"), new BenchFinding(2, "f", "store/x.py:1", "unrelated")], 0,
            Stats(steps: 6, tools: 5, wallMs: 30_000), 0.02));
        Out("one", "rename", "p", "REVIEW: findings  provider p\r\n  FINDING 1 (class d) store/order.py:3 - the order total moved\r\n");
        Out("one", "broken", "p", ReviewOutput.Write("p", "stalled: no event for 20 min", [], 0, null, 0));

        var (text, totals) = ReviewScore.Score(root, ["one"], Entries);

        var t = Assert.Single(totals);
        Assert.Equal((2, 3, 1, 1, 1), (t.Found, t.Total, t.Flagged, t.Clean, t.Extras));
        Assert.Equal(0.03, t.Usd, 6);
        Assert.StartsWith("== one / p: must-find 2 of 3; clean flagged 1 of 1; other findings 1; wall 42 s, steps 10, tool calls 8, tokens in/out 0k/0k, USD 0.03\n", text, StringComparison.Ordinal);
        Assert.Contains("  bound            FOUND  (b) ten loses the discount pack 1\n      1 (b) shop/discount.py:8 - eleven pays full price\n", text, StringComparison.Ordinal);
        Assert.Contains("  twin             missed (e) the cache pack 0\n", text, StringComparison.Ordinal);
        Assert.Contains("  rename           clean: FLAGGED (1 finding(s))\n", text, StringComparison.Ordinal);
        Assert.Contains("  broken           NO REVIEW: stalled: no event for 20 min", text, StringComparison.Ordinal);
        Assert.Contains("  absent           (no output)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Show_lists_the_findings_no_must_find_took()
    {
        Out("one", "twin", "p", ReviewOutput.Write("p", null,
            [new BenchFinding(1, "c", "store/invoice.py:5", "the copy keeps >"), new BenchFinding(2, "f", "store/x.py:1", "unrelated")], 0, null, 0));

        var (text, _) = ReviewScore.Score(root, ["one"], Entries, show: true);

        Assert.Contains("      + 2 (f) store/x.py:1 - unrelated\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_provider_of_a_label_is_scored_on_its_own_and_one_can_be_chosen()
    {
        Out("one", "bound", "alpha", ReviewOutput.Write("alpha", null, [], 0, null, 0));
        Out("one", "bound", "beta-2", ReviewOutput.Write("beta-2", null, [new BenchFinding(1, "b", "shop/discount.py:7", "x")], 0, null, 0));

        Assert.Equal(["alpha", "beta-2"], ReviewScore.Score(root, ["one"], Entries).Totals.Select(t => t.Provider));
        Assert.Equal(1, Assert.Single(ReviewScore.Score(root, ["one"], Entries, onlyProvider: "beta-2").Totals).Found);
    }

    [Fact]
    public void A_missing_label_folder_is_said()
    {
        Assert.StartsWith("none: no such run folder", ReviewScore.Score(root, ["none"], Entries).Text, StringComparison.Ordinal);
    }

    private static JournalStats Stats(int steps, int tools, long wallMs) =>
        new(steps, new Dictionary<string, int> { ["read"] = tools }, [], null, 0, 0, 0, 0, 0, wallMs, "ok", null, "p");
}
