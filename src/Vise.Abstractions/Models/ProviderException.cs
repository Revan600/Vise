namespace Vise.Abstractions.Models;

/// <summary>Why a provider failed, which decides how long the pool leaves it alone.</summary>
public enum ProviderFailure
{
    /// <summary>Overload, server or transport errors, a rate limit that did not clear.</summary>
    Transient,

    /// <summary>The account cannot pay or is refused: balance, quota, billing, a bad key.</summary>
    Account,

    /// <summary>The provider's requests for the day are spent.</summary>
    DayLimit,
}

/// <summary>A provider failure that retries did not cure.</summary>
public sealed class ProviderException(string message, ProviderFailure failure = ProviderFailure.Transient) : Exception(message)
{
    public ProviderFailure Failure { get; } = failure;
}
