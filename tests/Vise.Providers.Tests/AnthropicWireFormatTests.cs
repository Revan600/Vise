using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Wire;

namespace Vise.Providers.Tests;

public class AnthropicWireFormatTests
{
    private readonly AnthropicWireFormat wire = new();

    private static ModelRequest WithForeignToolTurn() => new("sys", [],
    [
        ChatMessage.UserText("q"),
        new ChatMessage(ChatRole.Assistant, [new ToolUseBlock("c1", "read", [])]),
        new ChatMessage(ChatRole.User, [new ToolResultBlock("c1", "x", false)]),
    ]);

    [Fact]
    public void A_tool_turn_without_thinking_gets_a_stand_in_when_thinking_is_on()
    {
        var assistant = wire.BuildRequest(WithForeignToolTurn(), Settings.Anthropic(ThinkingStyle.Effort))["messages"]![1]!["content"]!.AsArray();

        Assert.Equal("thinking", assistant[0]!["type"]!.GetValue<string>());
        Assert.Equal(AnthropicWireFormat.StandInThinking, assistant[0]!["thinking"]!.GetValue<string>());
    }

    [Fact]
    public void A_request_for_text_only_keeps_the_tools_and_sets_tool_choice_none()
    {
        var schema = new Vise.Abstractions.Tools.ToolSchema("read", "Read a file.", new JsonObject { ["type"] = "object" });
        var messages = new[] { ChatMessage.UserText("q") };

        var textOnly = wire.BuildRequest(new ModelRequest("sys", [schema], messages, NoToolCalls: true), Settings.Anthropic(ThinkingStyle.Effort));
        var usual = wire.BuildRequest(new ModelRequest("sys", [schema], messages), Settings.Anthropic(ThinkingStyle.Effort));

        Assert.Equal("none", textOnly["tool_choice"]!["type"]!.GetValue<string>());
        Assert.Single(textOnly["tools"]!.AsArray());
        Assert.Null(usual["tool_choice"]);
    }

    [Fact]
    public void No_stand_in_when_thinking_is_off()
    {
        var assistant = wire.BuildRequest(WithForeignToolTurn(), Settings.Anthropic(ThinkingStyle.Effort, "off"))["messages"]![1]!["content"]!.AsArray();

        Assert.Equal("tool_use", Assert.Single(assistant)!["type"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("low", 64_000, 4_000)]
    [InlineData("high", 64_000, 16_000)]
    [InlineData("max", 64_000, 32_000)]
    [InlineData("max", 32_000, 31_999)]
    [InlineData("high", 8_000, 7_999)]
    public void Budget_thinking_takes_its_budget_from_the_effort_below_max_tokens(string effort, int maxTokens, int budget)
    {
        var body = wire.BuildRequest(new ModelRequest("s", [], [ChatMessage.UserText("q")]), Settings.Anthropic(ThinkingStyle.Budget, effort) with { MaxTokens = maxTokens });

        Assert.Equal(budget, body["thinking"]!["budget_tokens"]!.GetValue<int>());
        Assert.True(budget < body["max_tokens"]!.GetValue<int>());
    }

    [Fact]
    public void Max_tokens_too_small_for_a_budget_is_a_config_error_that_names_the_provider()
    {
        var error = Assert.Throws<Vise.Config.ConfigException>(() =>
            wire.BuildRequest(new ModelRequest("s", [], [ChatMessage.UserText("q")]), Settings.Anthropic(ThinkingStyle.Budget) with { MaxTokens = 1_000 }));

        Assert.Contains("test-anthropic", error.Message);
    }

    [Fact]
    public void No_thinking_style_sends_no_thinking_field_and_effort_off_asks_for_none()
    {
        var none = wire.BuildRequest(new ModelRequest("s", [], [ChatMessage.UserText("q")]), Settings.Anthropic(ThinkingStyle.None));
        var off = wire.BuildRequest(new ModelRequest("s", [], [ChatMessage.UserText("q")]), Settings.Anthropic(ThinkingStyle.Budget, "off"));

        Assert.Null(none["thinking"]);
        Assert.Equal("disabled", off["thinking"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void A_thinking_block_with_its_signature_goes_back_unchanged()
    {
        var original = JsonNode.Parse("""{"type":"thinking","thinking":"t","signature":"sig"}""")!;
        var request = new ModelRequest("s", [], [ChatMessage.UserText("q"), new ChatMessage(ChatRole.Assistant, [new ThinkingBlock("t", original), new TextBlock("a")])]);

        var block = wire.BuildRequest(request, Settings.Anthropic())["messages"]![1]!["content"]![0]!;

        Assert.Equal("sig", block["signature"]!.GetValue<string>());
    }

    [Fact]
    public void Response_reads_usage_tool_calls_and_stop_reason()
    {
        var body = JsonNode.Parse("""
            {"id":"msg_1","stop_reason":"tool_use",
             "content":[{"type":"thinking","thinking":"hm"},{"type":"tool_use","id":"t1","name":"files","input":{"glob":"*.cs"}}],
             "usage":{"input_tokens":10,"cache_read_input_tokens":90,"cache_creation_input_tokens":5,"output_tokens":7}}
            """)!.AsObject();

        var response = wire.ParseResponse(body);

        Assert.Equal(new TokenUsage(10, 90, 5, 7, 0), response.Usage);
        Assert.Equal(StopReason.ToolUse, response.StopReason);
        Assert.Equal("*.cs", Assert.Single(response.Content.OfType<ToolUseBlock>()).Input["glob"]!.GetValue<string>());
        Assert.Null(response.CostUsd);
    }

    [Fact]
    public void Redacted_thinking_comes_back_as_it_came()
    {
        var body = JsonNode.Parse("""
            {"stop_reason":"tool_use","content":[{"type":"redacted_thinking","data":"enc"},{"type":"tool_use","id":"t1","name":"read","input":{}}]}
            """)!.AsObject();

        var response = wire.ParseResponse(body);
        var request = new ModelRequest("s", [], [ChatMessage.UserText("q"), new ChatMessage(ChatRole.Assistant, response.Content)]);
        var sent = wire.BuildRequest(request, Settings.Anthropic())["messages"]![1]!["content"]![0]!;

        Assert.Equal("redacted_thinking", sent["type"]!.GetValue<string>());
        Assert.Equal("enc", sent["data"]!.GetValue<string>());
    }

    [Fact]
    public void The_prompt_cache_marks_the_system_prompt_and_the_newest_block_only_when_asked()
    {
        var request = new ModelRequest("sys", [], [ChatMessage.UserText("q"), new ChatMessage(ChatRole.Assistant, [new TextBlock("a")]), ChatMessage.UserText("more")]);

        var cached = wire.BuildRequest(request, Settings.Anthropic() with { PromptCache = true });
        var plain = wire.BuildRequest(request, Settings.Anthropic());

        Assert.Equal("ephemeral", cached["system"]![0]!["cache_control"]!["type"]!.GetValue<string>());
        Assert.Equal("ephemeral", cached["messages"]![2]!["content"]![0]!["cache_control"]!["type"]!.GetValue<string>());
        Assert.Null(cached["messages"]![0]!["content"]![0]!["cache_control"]);
        Assert.Equal("sys", plain["system"]!.GetValue<string>());
        Assert.Null(plain["tools"]);
    }
}
