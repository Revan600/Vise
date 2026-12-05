namespace Vise.Abstractions.Models;

/// <summary>A provider failure that retries did not cure.</summary>
public sealed class ProviderException(string message) : Exception(message);
