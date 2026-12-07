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

    /// <summary>
    /// The prompt and its answer are over the model's context window: no fault of the provider, and another try of the same
    /// request fails the same way; the conversation must get shorter.
    /// </summary>
    ContextTooLong,
}

/// <summary>A provider failure that retries did not cure.</summary>
public sealed class ProviderException(string message, ProviderFailure failure = ProviderFailure.Transient) : Exception(message)
{
    public ProviderFailure Failure { get; } = failure;

    /// <summary>With <see cref="ProviderFailure.ContextTooLong"/>: the window the provider named, in tokens, when it named one.</summary>
    public long? ContextWindow { get; init; }
}
