using Vise.Abstractions.Models;
using Vise.Config.Providers;

namespace Vise.Providers.Pool;

/// <summary>A provider the pool may use, with its key.</summary>
public sealed record PoolPick(ProviderSettings Settings, string Key);

/// <summary>
/// The providers an implementer may move to: enabled, not review-only, with a key, not cooling down and not yet tried in
/// this run, picked at random by weight. A provider given up for a failure cools down for every run of the machine.
/// </summary>
public sealed class ProviderPool(ProviderCatalog catalog, Func<ProviderSettings, string?> key, ProviderHealth health, TimeProvider time, Random random)
{
    private readonly HashSet<string> tried = new(StringComparer.OrdinalIgnoreCase);

    public PoolSettings Settings => catalog.Pool;

    /// <summary>Whether a failing provider can be given up for another one at all.</summary>
    public bool CanSwitch(string current) =>
        Settings.SwitchAfter > 0 && catalog.Providers.Any(p => Usable(p) && !p.Name.Equals(current, StringComparison.OrdinalIgnoreCase));

    /// <summary>A provider to start on (<c>--provider auto</c>).</summary>
    public PoolPick? Pick() => Next(health.Cooling());

    /// <param name="failure">The failure that gave <paramref name="current"/> up, or null when it was only busy (all seats taken): then it does not cool down.</param>
    public PoolPick? NextAfter(string current, ProviderFailure? failure, string reason)
    {
        tried.Add(current);
        if (failure is { } kind)
        {
            health.Cool(current, ProviderHealth.Until(kind, Settings, time.GetUtcNow()), reason);
        }

        return Next(health.Cooling());
    }

    private PoolPick? Next(IReadOnlyDictionary<string, Cooldown> cooling)
    {
        var candidates = catalog.Providers.Where(p => Usable(p) && !tried.Contains(p.Name) && !cooling.ContainsKey(p.Name)).ToList();
        while (candidates.Count > 0)
        {
            var pick = Weighted(candidates);
            candidates.Remove(pick);
            tried.Add(pick.Name);
            if (key(pick) is { Length: > 0 } found)
            {
                return new PoolPick(pick, found);
            }
        }

        return null;
    }

    private ProviderSettings Weighted(List<ProviderSettings> candidates)
    {
        var roll = random.Next(candidates.Sum(p => Math.Max(1, p.Weight)));
        foreach (var candidate in candidates)
        {
            roll -= Math.Max(1, candidate.Weight);
            if (roll < 0)
            {
                return candidate;
            }
        }

        return candidates[^1];
    }

    private static bool Usable(ProviderSettings provider) => provider.Enabled && !provider.ReviewOnly;
}
