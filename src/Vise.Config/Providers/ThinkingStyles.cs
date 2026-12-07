namespace Vise.Config.Providers;

/// <summary>
/// How a provider is asked to reason when its file leaves it to Vise (<see cref="ThinkingStyle.Auto"/>): by its API and
/// server. People set the level (<c>effort</c>); the field that carries it differs from server to server.
/// </summary>
public static class ThinkingStyles
{
    /// <summary>
    /// The style a provider's requests use: none without an effort; else the one its file names, or the one its API and
    /// server take.
    /// </summary>
    public static ThinkingStyle Of(ProviderSettings settings)
    {
        if (settings.Effort is null)
        {
            return ThinkingStyle.None;
        }

        if (settings.Thinking != ThinkingStyle.Auto)
        {
            return settings.Thinking;
        }

        var host = Uri.TryCreate(settings.Url, UriKind.Absolute, out var uri) ? uri.Host : "";
        bool On(string domain) => host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
        return settings.Api switch
        {
            // Claude: adaptive thinking with output_config.effort; budget_tokens is refused by current models.
            ProviderApi.Anthropic when On("anthropic.com") => ThinkingStyle.Adaptive,
            // DeepSeek's Anthropic endpoint: thinking with output_config.effort.
            ProviderApi.Anthropic when On("deepseek.com") => ThinkingStyle.Effort,
            // Z.ai and other Anthropic-style servers: the classic thinking with a token budget.
            ProviderApi.Anthropic => ThinkingStyle.Budget,
            ProviderApi.OpenAi when On("openrouter.ai") => ThinkingStyle.OpenRouter,
            ProviderApi.OpenAi when On("googleapis.com") => ThinkingStyle.ReasoningEffort,
            _ => ThinkingStyle.Standard,
        };
    }
}
