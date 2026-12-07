using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Pricing;

namespace Vise.Providers.Tests;

public class PriceTableCostTests
{
    private static ModelResponse Response(double? reported) =>
        new([], StopReason.EndTurn, new TokenUsage(1_000_000, 2_000_000, 0, 500_000, 0), reported, null, null);

    private sealed class At(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private const string DeepSeekPeak = "Mon-Fri 01:00-04:00,06:00-10:00";

    [Fact]
    public void The_reported_cost_wins_over_the_table() =>
        Assert.Equal(0.5, new PriceTableCost(new TokenPrice(1, 1, 1, 1)).Cost(Response(0.5)));

    [Fact]
    public void The_table_prices_each_kind_of_token() =>
        Assert.Equal(0.3 + 2 * 0.01 + 0.5 * 1.2, new PriceTableCost(new TokenPrice(0.3, 0.01, 0, 1.2)).Cost(Response(null))!.Value, 9);

    [Fact]
    public void No_table_and_no_report_is_unknown() =>
        Assert.Null(new PriceTableCost(null).Cost(Response(null)));

    [Theory]
    // Monday 2026-12-07: 02:30 and 09:59 are peak; 05:00, 10:00 and Saturday are not.
    [InlineData("2026-12-07T02:30:00Z", 1.0)]
    [InlineData("2026-12-07T09:59:00Z", 1.0)]
    [InlineData("2026-12-07T05:00:00Z", 0.5)]
    [InlineData("2026-12-07T10:00:00Z", 0.5)]
    [InlineData("2026-12-12T02:30:00Z", 0.5)]
    public void Off_peak_hours_cost_the_factor_of_the_table(string at, double share)
    {
        var price = new TokenPrice(0.3, 0.01, 0, 1.2, DeepSeekPeak, 0.5);
        var full = 0.3 + 2 * 0.01 + 0.5 * 1.2;

        Assert.Equal(full * share, new PriceTableCost(price, new At(DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture))).Cost(Response(null))!.Value, 9);
    }

    [Theory]
    [InlineData("whenever")]
    [InlineData("Someday 01:00-02:00")]
    public void Peak_hours_it_cannot_read_are_always_peak(string spec) =>
        Assert.True(PriceTableCost.InPeak(spec, new DateTimeOffset(2026, 12, 12, 23, 0, 0, TimeSpan.Zero)));

    [Fact]
    public void The_peak_hours_and_factor_read_from_providers_json()
    {
        var json = """{"providers":[{"name":"ds","api":"anthropic","url":"https://x","model":"m","price":{"input":0.3,"cacheRead":0.006,"cacheWrite":0,"output":1.2,"peakUtc":"Mon-Fri 01:00-04:00","offPeakFactor":0.5}}]}""";
        var path = Path.Combine(Directory.CreateTempSubdirectory("vise-price-").FullName, "providers.json");
        File.WriteAllText(path, json);

        var price = ProviderCatalog.Load(path).Get("ds").Price!;

        Assert.Equal(("Mon-Fri 01:00-04:00", 0.5), (price.PeakUtc, price.OffPeakFactor));
    }
}
