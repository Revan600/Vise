using System.Text.Json.Nodes;

namespace Vise.Config.Providers;

public enum ProviderApi
{
    Anthropic,
    OpenAi,
}

/// <summary>How a provider is asked to reason.</summary>
public enum ThinkingStyle
{
    None,
    Effort,
    Budget,
    OpenRouter,
    ReasoningEffort,
}

/// <summary>USD per million tokens.</summary>
public sealed record TokenPrice(double Input, double CacheRead, double CacheWrite, double Output);

public sealed record ProviderSettings
{
    public required string Name { get; init; }

    public required ProviderApi Api { get; init; }

    public required string Url { get; init; }

    public required string Model { get; init; }

    public ThinkingStyle Thinking { get; init; } = ThinkingStyle.None;

    public string Effort { get; init; } = "high";

    public int MaxTokens { get; init; } = 32_000;

    public bool Bearer { get; init; }

    public string? KeyEnv { get; init; }

    public string? KeyFile { get; init; }

    public Dictionary<string, string>? Headers { get; init; }

    /// <summary>Sent as OpenRouter's <c>provider</c> object.</summary>
    public JsonObject? Routing { get; init; }

    public TokenPrice? Price { get; init; }

    public bool Enabled { get; init; } = true;
}

public sealed record ProvidersFile(List<ProviderSettings> Providers);
