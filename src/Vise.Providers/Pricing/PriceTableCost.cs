using System.Globalization;
using Vise.Abstractions.Models;
using Vise.Config.Providers;

namespace Vise.Providers.Pricing;

/// <summary>A reply's cost from the provider's price table when it reports none, off-peak hours at their factor.</summary>
public sealed class PriceTableCost(TokenPrice? price, TimeProvider? time = null) : ICostCalculator
{
    private const double PerMillion = 1_000_000d;
    private static readonly string[] Days = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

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
        var cost = (u.Input * price.Input + u.CacheRead * price.CacheRead + u.CacheWrite * price.CacheWrite + u.Output * price.Output) / PerMillion;
        return price.PeakUtc is { Length: > 0 } peak && !InPeak(peak, (time ?? TimeProvider.System).GetUtcNow()) ? cost * price.OffPeakFactor : cost;
    }

    /// <summary>Whether a moment falls in the peak hours <c>"Mon-Fri 01:00-04:00,06:00-10:00"</c> (UTC); a spec it cannot read is always peak.</summary>
    public static bool InPeak(string spec, DateTimeOffset at)
    {
        var utc = at.ToUniversalTime();
        var parts = spec.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return true;
        }

        var range = parts[0].Split('-');
        var from = Array.IndexOf(Days, range[0]);
        var to = Array.IndexOf(Days, range.Length > 1 ? range[1] : range[0]);
        if (from < 0 || to < 0)
        {
            return true;
        }

        var day = (int)utc.DayOfWeek;
        if (day < from || day > to)
        {
            return false;
        }

        var minute = utc.Hour * 60 + utc.Minute;
        foreach (var window in parts[1].Split(','))
        {
            var ends = window.Split('-');
            if (ends.Length == 2 && TimeSpan.TryParse(ends[0], CultureInfo.InvariantCulture, out var start)
                && TimeSpan.TryParse(ends[1], CultureInfo.InvariantCulture, out var end) && minute >= start.TotalMinutes && minute < end.TotalMinutes)
            {
                return true;
            }
        }

        return false;
    }
}
