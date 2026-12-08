namespace Vise.Review.Tests;

public sealed class ReviewAnswerTests
{
    private static int? Lines(string path) => path == "shop/discount.py" ? 10 : null;

    private const string Findings = """
        **REVIEW: findings**

        ### FINDING 1
        CLASS: b
        WHERE: shop/discount.py:7
        WHAT: an order of exactly ten pays full price.
        SCENARIO: quantity 10 -> bulk_discount returns 0.0
        EVIDENCE: shop/discount.py:7 - compares with >; shop/discount.py:1 - the rule says "or more"
        VERDICT: CONFIRMED

        SCENARIOS:
        S1: an order of 10 | base: full price | work: full price | WRONG - FINDING 1
        S2: an order of 11 | base: discount | work: discount | right (shop/discount.py:7)

        PACK:
        P1: ok - read shop/discount.py:7, the only caller
        """;

    [Fact]
    public void A_well_formed_reply_is_read_into_its_parts()
    {
        var parsed = ReviewAnswer.Parse(Findings, [], Lines, packItems: 1);

        Assert.Empty(parsed.Problems);
        Assert.Equal("findings", parsed.Verdict);
        var finding = Assert.Single(parsed.Findings);
        Assert.Equal((1, "b", "shop/discount.py:7", "CONFIRMED"), (finding.Id, finding.Class, finding.Where, finding.Verdict));
        Assert.Equal(2, parsed.Scenarios.Count);
        Assert.False(parsed.Green);
    }

    [Theory]
    [InlineData("WHERE: shop/discount.py:7", "WHERE: shop/other.py:7", "not a file of the workspace")]
    [InlineData("WHERE: shop/discount.py:7", "WHERE: shop/discount.py:70", "which has lines 1 to 10")]
    [InlineData("WHERE: shop/discount.py:7", "WHERE: shop/discount.py:0", "which has lines 1 to 10")]
    [InlineData("WHERE: shop/discount.py:7", "WHERE: shop/discount.py:99999999999", "which has lines 1 to 10")]
    [InlineData("EVIDENCE: shop/discount.py:7", "EVIDENCE: shop/missing.py:7", "EVIDENCE names shop/missing.py, which is not a file")]
    [InlineData("shop/discount.py:1 - the rule", "shop/discount.py:40 - the rule", "EVIDENCE names line 40 of shop/discount.py")]
    [InlineData("WRONG - FINDING 1", "WRONG - FINDING 12", "no SCENARIOS row ends in 'WRONG - FINDING 1'")]
    [InlineData("VERDICT: CONFIRMED", "VERDICT: PLAUSIBLE", "PLAUSIBLE is not an answer")]
    [InlineData("SCENARIO: quantity 10 -> bulk_discount returns 0.0", "SCENARIO: ten items", "input or state -> wrong behaviour")]
    [InlineData("CLASS: b", "CLASS: bug", "CLASS is one letter")]
    [InlineData("S1: an order of 10 | base: full price | work: full price | WRONG - FINDING 1", "S1: an order of 10 | right", "no SCENARIOS row ends in 'WRONG - FINDING 1'")]
    [InlineData("P1: ok - read shop/discount.py:7, the only caller", "", "no answer to P1")]
    [InlineData("**REVIEW: findings**", "**REVIEW: green**", "'REVIEW: green' with a finding")]
    public void A_reply_out_of_form_is_sent_back_with_what_is_wrong(string good, string bad, string problem)
    {
        var parsed = ReviewAnswer.Parse(Findings.Replace(good, bad, StringComparison.Ordinal), [], Lines, packItems: 1);

        Assert.Contains(parsed.Problems, p => p.Contains(problem, StringComparison.Ordinal));
    }

    [Fact]
    public void A_later_round_rules_on_every_open_finding()
    {
        const string reply = """
            REVIEW: green
            RULING 1: FIXED - shop/discount.py:7 now compares with >=
            SCENARIOS:
            S1: an order of 10 | base: full price | work: discount | right (shop/discount.py:1)
            """;

        var parsed = ReviewAnswer.Parse(reply, [1], Lines);
        var missing = ReviewAnswer.Parse(reply.Replace("RULING 1", "RULING 2", StringComparison.Ordinal), [1], Lines);

        Assert.Empty(parsed.Problems);
        Assert.True(parsed.Green);
        Assert.Contains(missing.Problems, p => p.Contains("no 'RULING 1", StringComparison.Ordinal));
        Assert.Contains(missing.Problems, p => p.Contains("there is no open finding 2", StringComparison.Ordinal));
    }

    [Fact]
    public void A_finding_ruled_on_twice_is_sent_back()
    {
        const string reply = """
            REVIEW: findings
            RULING 1: FIXED - shop/discount.py:7 now compares with >=
            RULING 1: OPEN - shop/discount.py:7 still misses the tenth item
            """;

        Assert.Contains(ReviewAnswer.Parse(reply, [1], Lines).Problems, p => p.StartsWith("RULING 1 appears 2 times", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("EVIDENCE: shop/discount.py:7 - compares with >; order.total:0 is the edge; see https://example.com:8080/doc")]
    [InlineData(@"EVIDENCE: shop\discount.py:7 - compares with >; at 10:30 the cart closes")]
    [InlineData("EVIDENCE: Makefile:3 - the build; shop/discount.py:7")]
    public void A_name_a_url_or_a_time_beside_a_place_is_no_false_place(string evidence)
    {
        var parsed = ReviewAnswer.Parse(Findings.Replace("EVIDENCE: shop/discount.py:7 - compares with >; shop/discount.py:1 - the rule says \"or more\"", evidence, StringComparison.Ordinal),
            [], p => p is "shop/discount.py" or "Makefile" ? 10 : null, packItems: 1);

        Assert.Empty(parsed.Problems);
    }

    [Theory]
    [InlineData("EVIDENCE: order.total:0 is the edge", "EVIDENCE names no path:line")]
    [InlineData("EVIDENCE: Makefile:30 - the build", "EVIDENCE names line 30 of Makefile")]
    public void Evidence_without_a_real_place_is_sent_back(string evidence, string problem)
    {
        var parsed = ReviewAnswer.Parse(Findings.Replace("EVIDENCE: shop/discount.py:7 - compares with >; shop/discount.py:1 - the rule says \"or more\"", evidence, StringComparison.Ordinal),
            [], p => p is "shop/discount.py" or "Makefile" ? 10 : null, packItems: 1);

        Assert.Contains(parsed.Problems, p => p.Contains(problem, StringComparison.Ordinal));
    }

    [Fact]
    public void A_finding_with_a_title_on_its_line_is_read_and_the_title_stands_for_what()
    {
        var titled = Findings.Replace("### FINDING 1", "### FINDING 1: ten items pay full price", StringComparison.Ordinal)
            .Replace("WHAT: an order of exactly ten pays full price.\n", "", StringComparison.Ordinal);

        var parsed = ReviewAnswer.Parse(titled, [], Lines, packItems: 1);

        Assert.Empty(parsed.Problems);
        Assert.Equal("ten items pay full price", Assert.Single(parsed.Findings).What);
    }

    [Fact]
    public void A_green_reply_still_needs_its_scenarios()
    {
        Assert.Contains(ReviewAnswer.Parse("REVIEW: green", [], Lines).Problems, p => p.Contains("no SCENARIOS rows", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_evidence_file_cited_several_times_is_reported_once()
    {
        var reply = Findings.Replace(
            "EVIDENCE: shop/discount.py:7 - compares with >; shop/discount.py:1 - the rule says \"or more\"",
            "EVIDENCE: third_party/blink/range.cc:10 - first; third_party/blink/range.cc:20 - second",
            StringComparison.Ordinal);

        var problems = ReviewAnswer.Parse(reply, [], Lines, packItems: 1).Problems;

        Assert.Single(problems, p => p.Contains("third_party/blink/range.cc", StringComparison.Ordinal));
    }
}
