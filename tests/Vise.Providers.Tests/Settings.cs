using Vise.Config.Providers;

namespace Vise.Providers.Tests;

internal static class Settings
{
    public static ProviderSettings OpenAi(ThinkingStyle thinking = ThinkingStyle.None, string effort = "high") => new()
    {
        Name = "test-openai",
        Api = ProviderApi.OpenAi,
        Url = "https://example.test/v1/chat/completions",
        Model = "model-x",
        Thinking = thinking,
        Effort = effort,
    };

    public static ProviderSettings Anthropic(ThinkingStyle thinking = ThinkingStyle.Effort, string effort = "high") => new()
    {
        Name = "test-anthropic",
        Api = ProviderApi.Anthropic,
        Url = "https://example.test/v1/messages",
        Model = "model-a",
        Thinking = thinking,
        Effort = effort,
    };
}
