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

    /// <summary>
    /// Whether a moment falls in the peak hours <c>"Mon-Fri 01:00-04:00,06:00-10:00"</c> (UTC). A day range may wrap the
    /// week (<c>Fri-Mon</c>), a window may cross midnight (<c>22:00-02:00</c>: its hours after midnight belong to the day it
    /// started) and may end at <c>24:00</c>. A spec it cannot read, in any part, is always peak.
    /// </summary>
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
        if (range.Length > 2 || from < 0 || to < 0)
        {
            return true;
        }

        var windows = parts[1].Split(',');
        var spans = new (int Start, int End)[windows.Length];
        for (var i = 0; i < windows.Length; i++)
        {
            var ends = windows[i].Split('-');
            if (ends.Length != 2 || Minute(ends[0]) is not { } start || Minute(ends[1]) is not { } end || start == end || start == DayMinutes)
            {
                return true;
            }

            spans[i] = (start, end);
        }

        var day = (int)utc.DayOfWeek;
        var yesterday = (day + 6) % 7;
        var minute = utc.Hour * 60 + utc.Minute;
        foreach (var (start, end) in spans)
        {
            var inPeak = start < end
                ? Covers(from, to, day) && minute >= start && minute < end
                : (Covers(from, to, day) && minute >= start) || (Covers(from, to, yesterday) && minute < end);
            if (inPeak)
            {
                return true;
            }
        }

        return false;
    }

    private const int DayMinutes = 24 * 60;

    // A day range, wrapping the week when it ends before it starts.
    private static bool Covers(int from, int to, int day) => from <= to ? day >= from && day <= to : day >= from || day <= to;

    // "HH:MM" from 00:00 to 24:00, as minutes of the day.
    private static int? Minute(string text)
    {
        var colon = text.IndexOf(':');
        if (colon < 1 || !int.TryParse(text.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(text.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            || text.Length - colon - 1 != 2 || minutes > 59)
        {
            return null;
        }

        var total = hours * 60 + minutes;
        return total <= DayMinutes ? total : null;
    }
}
