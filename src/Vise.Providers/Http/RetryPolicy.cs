namespace Vise.Providers.Http;

/// <summary>When to wait and when to give up.</summary>
public sealed record RetryPolicy
{
    public int ServerErrorRetries { get; init; } = 6;

    public TimeSpan RateLimitBudget { get; init; } = TimeSpan.FromMinutes(15);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>5, 10, 20, 40, 80, 120 s, plus up to 3 s of jitter.</summary>
    public TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(MaxBackoff.TotalSeconds, 5 * Math.Pow(2, Math.Max(0, attempt - 1))) + Random.Shared.NextDouble() * 3);
}
