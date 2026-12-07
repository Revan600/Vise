using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Vise.Config.Providers;

public enum ProviderApi
{
    Anthropic,
    OpenAi,
}

/// <summary>How a provider is asked to reason; people set the level (<c>effort</c>), <see cref="Auto"/> picks the field.</summary>
public enum ThinkingStyle
{
    None,
    Effort,
    Budget,
    OpenRouter,
    ReasoningEffort,

    /// <summary>By the provider's API and server (<see cref="ThinkingStyles.Of"/>): the default.</summary>
    Auto,

    /// <summary>Claude: <c>thinking: {type: adaptive}</c> with <c>output_config.effort</c>.</summary>
    Adaptive,

    /// <summary>OpenAI's <c>reasoning_effort</c> (low, medium, high); off sends none, max sends high.</summary>
    Standard,
}

/// <summary>USD per million tokens.</summary>
/// <param name="PeakUtc">
/// When the prices hold in full, in UTC, as <c>"Mon-Fri 01:00-04:00,06:00-10:00"</c> (DeepSeek's peak hours); outside them
/// they are multiplied by <paramref name="OffPeakFactor"/>. Null: always in full.
/// </param>
public sealed record TokenPrice(double Input, double CacheRead, double CacheWrite, double Output, string? PeakUtc = null, double OffPeakFactor = 1);

public sealed record ProviderSettings
{
    public required string Name { get; init; }

    public required ProviderApi Api { get; init; }

    public required string Url { get; init; }

    public required string Model { get; init; }

    public ThinkingStyle Thinking { get; set; } = ThinkingStyle.Auto;

    /// <summary>
    /// off, low, medium, high or max, kept in lower case (the loader takes any case); unset sends no reasoning field at
    /// all, whatever <see cref="Thinking"/> says.
    /// </summary>
    public string? Effort { get; set => field = value?.ToLowerInvariant(); }

    public int MaxTokens { get; set; } = 32_000;

    /// <summary>The model's context window in tokens, prompt and answer together; 0 when it is not known.</summary>
    public long WindowTokens { get; set; }

    public bool Bearer { get; init; }

    public string? KeyEnv { get; init; }

    public string? KeyFile { get; init; }

    public Dictionary<string, string>? Headers { get; init; }

    /// <summary>
    /// Anthropic: marks the system prompt and the newest message for the prompt cache (<c>cache_control</c>), which the
    /// Anthropic API needs to cache at all; servers that cache on their own (DeepSeek) need it off.
    /// </summary>
    public bool PromptCache { get; set; }

    /// <summary>Sent as OpenRouter's <c>provider</c> object.</summary>
    public JsonObject? Routing { get; init; }

    /// <summary>The context window of each upstream of <see cref="Routing"/>'s order, as OpenRouter's live list gave it; not read from the file.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, long>? UpstreamWindows { get; init; }

    public TokenPrice? Price { get; init; }

    public bool Enabled { get; set; } = true;

    /// <summary>How often the pool picks this provider against the others.</summary>
    public int Weight { get; set; } = 1;

    /// <summary>Runs on this machine that may use the provider at once (seats); 0 is no limit.</summary>
    public int MaxConcurrent { get; set; }

    /// <summary>Reviews only: never an implementer's provider, nor a fallback in the pool.</summary>
    public bool ReviewOnly { get; set; }

    /// <summary>Requests a minute; 0 is no limit.</summary>
    public int Rpm { get; set; }

    /// <summary>Input tokens a minute; 0 is no limit.</summary>
    public long Tpm { get; set; }

    /// <summary>Requests a UTC day; 0 is no limit.</summary>
    public int Rpd { get; set; }

    /// <summary>Cached input tokens count toward <see cref="Tpm"/>.</summary>
    public bool TpmCountsCached { get; set; } = true;
}

/// <summary>How a run moves between providers.</summary>
public sealed record PoolSettings
{
    /// <summary>Failed requests in a row after which the conversation moves to another provider; 0 never moves.</summary>
    public int SwitchAfter { get; set; } = 3;

    public double CooldownMinutes { get; set; } = 15;

    /// <summary>The cool-down after an account limit (balance, quota, billing, no key).</summary>
    public double AccountCooldownMinutes { get; set; } = 60;
}

public sealed record ProvidersFile(List<ProviderSettings> Providers, PoolSettings? Pool = null);
