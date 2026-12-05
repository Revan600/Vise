using Calc;
using Xunit;

namespace Calc.Tests;

public class PricesTests
{
    [Fact]
    public void Total_adds_all_prices() => Assert.Equal(6m, Prices.Total([1m, 2m, 3m]));

    [Fact]
    public void Average_of_prices() => Assert.Equal(2m, Prices.Average([1m, 2m, 3m]));

    [Fact]
    public void Average_of_no_prices_is_zero() => Assert.Equal(0m, Prices.Average([]));
}
