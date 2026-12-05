using Vise.Abstractions.Models;
using Vise.Config.Providers;

namespace Vise.Providers.Pricing;

public sealed class PriceTableCost(TokenPrice? price) : ICostCalculator
{
    private const double PerMillion = 1_000_000d;

    public double? Cost(ModelResponse response)
    {
        if (response.CostUsd is { } reported)
        {
            return reported;
        }

        if (price is null)
        {
            return null;
        }

        var u = response.Usage;
        return (u.Input * price.Input + u.CacheRead * price.CacheRead + u.CacheWrite * price.CacheWrite + u.Output * price.Output) / PerMillion;
    }
}
