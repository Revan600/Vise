using Vise.Abstractions.Models;
using Vise.Core.Agent;

namespace Vise.Core.Tests;

public sealed class CachePriceFitTests
{
    // USD per million: new input 0.075, cache read 0.0015, output 0.3 (a router's discounted DeepSeek endpoint).
    private static double Cost(TokenUsage u) => (u.Input * 0.075 + u.CacheWrite * 0.075 + u.CacheRead * 0.0015 + u.Output * 0.3) / 1e6;

    private static readonly TokenUsage[] Replies =
    [
        new(103, 19_840, 0, 168, 70),
        new(2_500, 19_900, 0, 400, 100),
        new(900, 22_300, 0, 90, 20),
        new(4_000, 23_100, 0, 1_200, 800),
    ];

    [Fact]
    public void Three_priced_replies_that_read_from_the_cache_give_the_ratio()
    {
        var fit = new CachePriceFit();
        foreach (var u in Replies[..3])
        {
            fit.Add(u, Cost(u));
        }

        Assert.Equal(50, fit.Ratio!.Value, 6);
    }

    [Fact]
    public void Two_replies_are_not_enough()
    {
        var fit = new CachePriceFit();
        foreach (var u in Replies[..2])
        {
            fit.Add(u, Cost(u));
        }

        Assert.Null(fit.Ratio);
    }

    [Fact]
    public void Without_cache_reads_the_cached_price_stays_unknown()
    {
        var fit = new CachePriceFit();
        foreach (var u in Replies)
        {
            var uncached = u with { CacheRead = 0 };
            fit.Add(uncached, Cost(uncached));
        }

        Assert.Null(fit.Ratio);
    }

    [Fact]
    public void Replies_without_a_cost_are_left_out()
    {
        var fit = new CachePriceFit();
        foreach (var u in Replies)
        {
            fit.Add(u, null);
        }

        Assert.Equal(0, fit.Replies);
        Assert.Null(fit.Ratio);
    }

    [Fact]
    public void A_free_cache_read_is_no_price_to_trim_by()
    {
        var fit = new CachePriceFit();
        foreach (var u in Replies)
        {
            fit.Add(u, (u.Input * 0.075 + u.Output * 0.3) / 1e6);
        }

        Assert.Null(fit.Ratio);
    }

    [Fact]
    public void Where_cache_writes_cost_more_than_new_input_the_ratio_is_against_the_write()
    {
        // USD per million as one provider bills them: new input 3, cache read 0.3, cache write 3.75, output 15. Taken as
        // one price, new input and cache writes would fit a ratio of about 21.6.
        TokenUsage[] replies =
        [
            new(3, 0, 6_000, 500, 0),
            new(50, 14_000, 2_000, 900, 0),
            new(4_000, 18_000, 300, 200, 0),
            new(3, 22_000, 9_000, 2_500, 0),
            new(20_000, 30_000, 700, 60, 0),
        ];
        var fit = new CachePriceFit();
        foreach (var u in replies)
        {
            fit.Add(u, (u.Input * 3 + u.CacheRead * 0.3 + u.CacheWrite * 3.75 + u.Output * 15) / 1e6);
        }

        Assert.Equal(12.5, fit.Ratio!.Value, 6);
    }

    [Fact]
    public void Costs_that_fit_a_negative_price_are_no_price_to_trim_by()
    {
        var fit = new CachePriceFit();
        foreach (var u in Replies)
        {
            fit.Add(u, (u.Input * 0.075 + u.CacheRead * 0.0015 - u.Output * 0.1) / 1e6);
        }

        Assert.Null(fit.Ratio);
    }
}
