namespace Calc;

public static class Prices
{
    public static decimal Total(IReadOnlyList<decimal> prices)
    {
        var total = 0m;
        foreach (var price in prices)
        {
            total += price;
        }

        return total;
    }

    public static decimal Average(IReadOnlyList<decimal> prices) => Total(prices) / prices.Count;
}
