using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Wire;

namespace Vise.Providers.Tests;

public sealed class ThinkingStylesTests
{
    private static ProviderSettings Provider(ProviderApi api, string url, string? effort = "high", ThinkingStyle thinking = ThinkingStyle.Auto) => new()
    {
        Name = "p",
        Api = api,
        Url = url,
        Model = "m",
        Thinking = thinking,
        Effort = effort,
    };

    private static ModelRequest Request() => new("sys", [], [ChatMessage.UserText("q")]);

    [Theory]
    [InlineData(ProviderApi.Anthropic, "https://api.anthropic.com/v1/messages", ThinkingStyle.Adaptive)]
    [InlineData(ProviderApi.Anthropic, "https://api.deepseek.com/anthropic/v1/messages", ThinkingStyle.Effort)]
    [InlineData(ProviderApi.Anthropic, "https://api.z.ai/api/anthropic/v1/messages", ThinkingStyle.Budget)]
    [InlineData(ProviderApi.Anthropic, "https://llm.example.test/v1/messages", ThinkingStyle.Budget)]
    [InlineData(ProviderApi.OpenAi, "https://openrouter.ai/api/v1/chat/completions", ThinkingStyle.OpenRouter)]
    [InlineData(ProviderApi.OpenAi, "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions", ThinkingStyle.ReasoningEffort)]
    [InlineData(ProviderApi.OpenAi, "https://opencode.ai/inference/go/openai/v1/chat/completions", ThinkingStyle.Standard)]
    [InlineData(ProviderApi.OpenAi, "http://localhost:8000/v1/chat/completions", ThinkingStyle.Standard)]
    public void The_style_follows_the_api_and_server(ProviderApi api, string url, ThinkingStyle style) =>
        Assert.Equal(style, ThinkingStyles.Of(Provider(api, url)));

    [Fact]
    public void A_style_the_file_names_holds_and_without_an_effort_there_is_none()
    {
        Assert.Equal(ThinkingStyle.Budget, ThinkingStyles.Of(Provider(ProviderApi.Anthropic, "https://api.anthropic.com", thinking: ThinkingStyle.Budget)));
        Assert.Equal(ThinkingStyle.None, ThinkingStyles.Of(Provider(ProviderApi.Anthropic, "https://api.anthropic.com", effort: null)));
        Assert.Equal(ThinkingStyle.None, ThinkingStyles.Of(Provider(ProviderApi.OpenAi, "https://openrouter.ai/api", effort: null, thinking: ThinkingStyle.OpenRouter)));
    }

    [Fact]
    public void Without_an_effort_no_request_carries_a_reasoning_field()
    {
        var openAi = new OpenAiWireFormat().BuildRequest(Request(), Provider(ProviderApi.OpenAi, "https://openrouter.ai/api/v1/chat/completions", effort: null));
        var anthropic = new AnthropicWireFormat().BuildRequest(Request(), Provider(ProviderApi.Anthropic, "https://api.anthropic.com/v1/messages", effort: null));

        Assert.Null(openAi["reasoning"]);
        Assert.Null(openAi["reasoning_effort"]);
        Assert.Null(anthropic["thinking"]);
        Assert.Null(anthropic["output_config"]);
    }

    [Theory]
    [InlineData("high", "adaptive", "high")]
    [InlineData("max", "adaptive", "max")]
    [InlineData("off", null, "low")]
    public void Claude_thinks_adaptively_at_the_effort_and_off_is_the_lowest_effort(string effort, string? thinking, string sent)
    {
        var body = new AnthropicWireFormat().BuildRequest(Request(), Provider(ProviderApi.Anthropic, "https://api.anthropic.com/v1/messages", effort));

        Assert.Equal(thinking, body["thinking"]?["type"]?.GetValue<string>());
        Assert.Equal(sent, body["output_config"]!["effort"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("low", "low")]
    [InlineData("medium", "medium")]
    [InlineData("high", "high")]
    [InlineData("max", "high")]
    [InlineData("off", null)]
    public void Other_openai_servers_get_the_standard_reasoning_effort(string effort, string? sent) =>
        Assert.Equal(sent, new OpenAiWireFormat().BuildRequest(Request(), Provider(ProviderApi.OpenAi, "https://opencode.ai/inference/go/openai/v1/chat/completions", effort))
            ["reasoning_effort"]?.GetValue<string>());
}
