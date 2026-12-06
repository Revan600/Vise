using Vise.Abstractions.Models;
using Vise.Config.Providers;

namespace Vise.Providers.Pool;

/// <summary>A provider the pool may use, with its key.</summary>
public sealed record PoolPick(ProviderSettings Settings, string Key);

/// <summary>
/// The providers an implementer may move to: enabled, not review-only, with a key, not cooling down and not given up in
/// this run, picked at random by weight. A provider given up for a failure cools down for every run of the machine; one
/// found busy is only passed over by the caller that found it so.
/// </summary>
public sealed class ProviderPool(ProviderCatalog catalog, Func<ProviderSettings, string?> key, ProviderHealth health, TimeProvider time, Random random)
{
    private readonly HashSet<string> givenUp = new(StringComparer.OrdinalIgnoreCase);

    public PoolSettings Settings => catalog.Pool;

    /// <summary>Whether a failing provider can be given up for another one now: one usable, with a key, not given up, not cooling.</summary>
    public bool CanSwitch(string current)
    {
        if (Settings.SwitchAfter <= 0)
        {
            return false;
        }

        var cooling = health.Cooling();
        return catalog.Providers.Any(p => !p.Name.Equals(current, StringComparison.OrdinalIgnoreCase) && Open(p, cooling, null) && key(p) is { Length: > 0 });
    }

    /// <summary>A provider to start on (<c>--provider auto</c>).</summary>
    public PoolPick? Pick() => Next(health.Cooling(), null);

    /// <param name="failure">The failure that gave <paramref name="current"/> up, or null when it was only busy (all seats taken): then it does not cool down.</param>
    /// <param name="passed">Providers the caller passes over this time (found busy); <paramref name="current"/> is added to it.</param>
    public PoolPick? NextAfter(string current, ProviderFailure? failure, string reason, ISet<string>? passed = null)
    {
        passed ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        passed.Add(current);
        if (failure is { } kind)
        {
            givenUp.Add(current);
            health.Cool(current, ProviderHealth.Until(kind, Settings, time.GetUtcNow()), reason);
        }

        return Next(health.Cooling(), passed);
    }

    private bool Open(ProviderSettings provider, IReadOnlyDictionary<string, Cooldown> cooling, ISet<string>? passed) =>
        Usable(provider) && !givenUp.Contains(provider.Name) && !cooling.ContainsKey(provider.Name) && passed?.Contains(provider.Name) != true;

    private PoolPick? Next(IReadOnlyDictionary<string, Cooldown> cooling, ISet<string>? passed)
    {
        var candidates = catalog.Providers.Where(p => Open(p, cooling, passed)).ToList();
        while (candidates.Count > 0)
        {
            var pick = Weighted(candidates);
            candidates.Remove(pick);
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
