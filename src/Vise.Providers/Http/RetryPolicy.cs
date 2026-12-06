namespace Vise.Providers.Http;

/// <summary>When to wait and when to give up.</summary>
public sealed record RetryPolicy
{
    public int ServerErrorRetries { get; init; } = 6;

    public TimeSpan RateLimitBudget { get; init; } = TimeSpan.FromMinutes(15);

    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(120);

    /// <summary>
    /// Failed requests in a row (rate limits, overload, server and transport errors) after which the provider is given up,
    /// so another one can take the conversation; 0 waits within the budgets above.
    /// </summary>
    public int GiveUpAfter { get; init; }

    /// <summary>5, 10, 20, 40, 80, 120 s, plus up to 3 s of jitter.</summary>
    public TimeSpan Backoff(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(MaxBackoff.TotalSeconds, 5 * Math.Pow(2, Math.Max(0, attempt - 1))) + Random.Shared.NextDouble() * 3);
}
