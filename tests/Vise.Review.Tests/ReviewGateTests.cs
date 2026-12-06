using System.Text.RegularExpressions;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;
using Vise.TestSupport;

namespace Vise.Review.Tests;

public sealed class ReviewGateTests
{
    private const string Diff = """
        diff --git a/shop/discount.py b/shop/discount.py
        --- a/shop/discount.py
        +++ b/shop/discount.py
        @@ -6,2 +6,2 @@
         def bulk_discount(quantity):
        -    return BULK_RATE if quantity > BULK_QUANTITY else 0.0
        +    return BULK_RATE if quantity >= BULK_QUANTITY else 0.0
        """;

    private const string Finding = """
        REVIEW: findings
        FINDING 1
        CLASS: d
        WHERE: shop/discount.py:7
        WHAT: the order total still uses the old rule.
        SCENARIO: quantity 10 -> total charges full price
        EVIDENCE: shop/order.py:4 - calls the old helper
        VERDICT: CONFIRMED
        SCENARIOS:
        S1: an order of 10 | base: full | work: full | WRONG - FINDING 1
        PACK:
        P1: ok - read shop/discount.py:6, nothing else calls it
        """;

    private const string StillOpen = """
        REVIEW: findings
        RULING 1: OPEN - shop/order.py:4 still calls the old helper
        SCENARIOS:
        S1: an order of 10 | base: full | work: full | WRONG - FINDING 1
        PACK:
        P1: ok - read shop/discount.py:6
        """;

    private const string Green = """
        REVIEW: green
        RULING 1: FIXED - shop/order.py:4 now calls bulk_discount
        SCENARIOS:
        S1: an order of 10 | base: full | work: discount | right (shop/discount.py:1)
        PACK:
        P1: ok - read shop/discount.py:6
        """;

    /// <summary>Answers in order; checks each answer the way the real reviewer's gate would, with the files it says it opened.</summary>
    private sealed class ScriptedReviewer(IReadOnlySet<string> opened, params string[] replies) : IReviewer
    {
        public List<string> Tasks { get; } = [];

        public Task<ReviewReply> ReviewAsync(string task, ReviewCheck check, CancellationToken cancellationToken)
        {
            Tasks.Add(task);
            var reply = replies[Tasks.Count - 1];
            return Task.FromResult(new ReviewReply(reply, check(reply, opened), 0.01, 3));
        }
    }

    private static readonly IReadOnlySet<string> OpenedAll = new HashSet<string> { "shop/discount.py" };

    private static ReviewGate Gate(IReviewer reviewer, int rounds = 3, bool pack = true)
    {
        var builder = new IndexBuilder(LanguageCatalog.BuiltIn(), SourceText.Utf8Only);
        var code = new CodeIndex(() => TreeIndex.Empty, () => new Dictionary<string, byte[]?>(), _ => null, builder);
        var facts = pack ? new FactPack(code, [new Regex("^tests/")], new Regex("assert")) : null;
        return new ReviewGate(reviewer, new FakeWorkChanges { DiffText = Diff }, facts, [new Regex("^tests/")], p => p.StartsWith("shop/", StringComparison.Ordinal) ? 20 : null, rounds);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_the_pack_the_task_carries_no_facts_and_the_reply_needs_no_pack_answers()
    {
        var reviewer = new ScriptedReviewer(OpenedAll, """
            REVIEW: green
            SCENARIOS:
            S1: an order of 10 | base: full | work: discount | right (shop/discount.py:1)
            """);
        var gate = Gate(reviewer, pack: false);

        await gate.CheckAsync("", Token);

        Assert.Equal(ReviewState.Green, gate.State);
        Assert.Equal(0, gate.Facts);
        Assert.DoesNotContain("PACK", reviewer.Tasks[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Findings_go_back_to_the_author_and_the_next_round_rules_on_them()
    {
        var reviewer = new ScriptedReviewer(OpenedAll, Finding, Green);
        var gate = Gate(reviewer);

        var first = await gate.CheckAsync("STATUS: done", Token);
        var second = await gate.CheckAsync("STATUS: done", Token);

        Assert.False(first.Passed, string.Join(" | ", gate.Lines));
        Assert.False(first.Stops);
        Assert.Contains("WHAT: the order total still uses the old rule.", first.Feedback);
        Assert.Contains("the work removes or rewrites the condition", reviewer.Tasks[0]);
        Assert.DoesNotContain("STATUS: done", reviewer.Tasks[0]);
        Assert.Contains("# Findings of the round before", reviewer.Tasks[1]);
        Assert.True(second.Passed);
        Assert.Equal(ReviewState.Green, gate.State);
        Assert.Equal("REVIEW: green (round 2)", gate.Lines[0]);
    }

    [Fact]
    public async Task A_finding_open_after_the_last_round_stops_the_run()
    {
        var gate = Gate(new ScriptedReviewer(OpenedAll, Finding, StillOpen), rounds: 2);

        await gate.CheckAsync("STATUS: done", Token);
        var last = await gate.CheckAsync("STATUS: done", Token);

        Assert.True(last.Stops);
        Assert.Contains("OPEN FINDING 1: shop/discount.py:7 - the order total still uses the old rule.", last.Feedback);
        Assert.Equal(ReviewState.Open, gate.State);
    }

    [Fact]
    public async Task A_reviewer_that_never_opened_the_changed_file_gives_no_usable_review()
    {
        var gate = Gate(new ScriptedReviewer(new HashSet<string>(), Finding));

        var verdict = await gate.CheckAsync("STATUS: done", Token);

        Assert.False(verdict.Passed);
        Assert.True(verdict.Stops);
        Assert.Equal(ReviewState.Unusable, gate.State);
        Assert.Contains(gate.Lines, l => l.Contains("you never opened shop/discount.py", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unusable_round_after_findings_stops_the_run_with_the_findings_still_open()
    {
        var gate = Gate(new ScriptedReviewer(OpenedAll, Finding, "I could not finish the review."));

        var first = await gate.CheckAsync("STATUS: done", Token);
        var second = await gate.CheckAsync("STATUS: done", Token);

        Assert.False(first.Stops);
        Assert.True(second.Stops);
        Assert.Equal(ReviewState.Unusable, gate.State);
        Assert.Contains("OPEN FINDING 1: shop/discount.py:7 - the order total still uses the old rule.", second.Feedback);
    }

    [Fact]
    public void The_diff_reader_numbers_base_and_work_lines()
    {
        var file = Assert.Single(UnifiedDiffReader.Read(Diff));

        Assert.Equal("shop/discount.py", file.Path);
        Assert.Equal([(' ', 6, 6), ('-', 7, 0), ('+', 0, 7)], file.Lines.Select(l => (l.Kind, l.OldLine, l.NewLine)));
    }
}
