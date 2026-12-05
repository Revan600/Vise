using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Pricing;

namespace Vise.Providers.Tests;

public class PriceTableCostTests
{
    private static ModelResponse Response(double? reported) =>
        new([], StopReason.EndTurn, new TokenUsage(1_000_000, 2_000_000, 0, 500_000, 0), reported, null, null);

    [Fact]
    public void The_reported_cost_wins_over_the_table() =>
        Assert.Equal(0.5, new PriceTableCost(new TokenPrice(1, 1, 1, 1)).Cost(Response(0.5)));

    [Fact]
    public void The_table_prices_each_kind_of_token() =>
        Assert.Equal(0.3 + 2 * 0.01 + 0.5 * 1.2, new PriceTableCost(new TokenPrice(0.3, 0.01, 0, 1.2)).Cost(Response(null))!.Value, 9);

    [Fact]
    public void No_table_and_no_report_is_unknown() =>
        Assert.Null(new PriceTableCost(null).Cost(Response(null)));
}
