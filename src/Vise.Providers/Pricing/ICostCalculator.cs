using Vise.Abstractions.Models;

namespace Vise.Providers.Pricing;

public interface ICostCalculator
{
    /// <summary>USD for one reply: what the provider reported, else the configured price, else null.</summary>
    double? Cost(ModelResponse response);
}
