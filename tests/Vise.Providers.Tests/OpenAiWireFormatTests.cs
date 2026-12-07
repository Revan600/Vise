using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Abstractions.Tools;
using Vise.Config.Providers;
using Vise.Providers.Wire;

namespace Vise.Providers.Tests;

public class OpenAiWireFormatTests
{
    private readonly OpenAiWireFormat wire = new();

    [Fact]
    public void A_tool_call_left_as_text_is_a_fault_while_a_call_or_plain_text_is_not()
    {
        // As one upstream answered: the call in the template's own markup, with no tool_calls.
        static JsonObject Reply(string content, bool call = false) => new()
        {
            ["choices"] = new JsonArray(new JsonObject
            {
                ["message"] = new JsonObject
                {
                    ["content"] = content,
                    ["tool_calls"] = call ? new JsonArray(new JsonObject { ["id"] = "c1" }) : null,
                },
            }),
        };
        const string leaked = "<｜DSML｜ calls>\n<｜DSML｜ invoke name=\"edit\">";

        Assert.Equal("a tool call left as text (<｜DSML｜), not as a call", wire.Fault(Reply(leaked)));
        Assert.Null(wire.Fault(Reply(leaked, call: true)));
        Assert.Null(wire.Fault(Reply("STATUS: done\nThe <tool_call> tag in a report is plain text.")));
        Assert.Null(wire.Fault(new JsonObject()));
    }

    private static readonly ToolSchema ReadSchema = new("read", "Read a file.", new JsonObject { ["type"] = "object" });

    [Fact]
    public void Request_puts_the_system_prompt_first_and_tool_results_as_tool_messages()
    {
        var request = new ModelRequest("sys", [ReadSchema],
        [
            ChatMessage.UserText("question"),
            new ChatMessage(ChatRole.Assistant, [new ToolUseBlock("c1", "read", new JsonObject { ["path"] = "a.cs" })]),
            new ChatMessage(ChatRole.User, [new ToolResultBlock("c1", "text of a.cs", false)]),
        ]);

        var messages = wire.BuildRequest(request, Settings.OpenAi())["messages"]!.AsArray();

        Assert.Equal(["system", "user", "assistant", "tool"], messages.Select(m => m!["role"]!.GetValue<string>()));
        Assert.Equal("c1", messages[2]!["tool_calls"]![0]!["id"]!.GetValue<string>());
        Assert.Equal("""{"path":"a.cs"}""", messages[2]!["tool_calls"]![0]!["function"]!["arguments"]!.GetValue<string>());
        Assert.Equal("c1", messages[3]!["tool_call_id"]!.GetValue<string>());
    }

    [Fact]
    public void A_request_for_text_only_keeps_the_tools_and_sets_tool_choice_none()
    {
        var messages = new[] { ChatMessage.UserText("q") };

        var textOnly = wire.BuildRequest(new ModelRequest("sys", [ReadSchema], messages, NoToolCalls: true), Settings.OpenAi());
        var usual = wire.BuildRequest(new ModelRequest("sys", [ReadSchema], messages), Settings.OpenAi());

        Assert.Equal("none", textOnly["tool_choice"]!.GetValue<string>());
        Assert.Single(textOnly["tools"]!.AsArray());
        Assert.Null(usual["tool_choice"]);
    }

    [Fact]
    public void OpenRouter_reasoning_details_go_back_as_they_came()
    {
        var details = JsonNode.Parse("""[{"type":"reasoning.encrypted","data":"xyz"}]""")!;
        var thinking = new ThinkingBlock("plain text", new JsonObject { [OpenAiWireFormat.ReasoningDetailsKey] = details });
        var request = new ModelRequest("sys", [], [ChatMessage.UserText("q"), new ChatMessage(ChatRole.Assistant, [thinking, new TextBlock("a")])]);

        var assistant = wire.BuildRequest(request, Settings.OpenAi())["messages"]![2]!;

        Assert.True(JsonNode.DeepEquals(details, assistant[OpenAiWireFormat.ReasoningDetailsKey]));
        Assert.Null(assistant["reasoning_content"]);
    }

    [Fact]
    public void Reasoning_text_without_details_goes_back_as_reasoning_content()
    {
        var request = new ModelRequest("sys", [], [ChatMessage.UserText("q"), new ChatMessage(ChatRole.Assistant, [new ThinkingBlock("why"), new TextBlock("a")])]);

        var assistant = wire.BuildRequest(request, Settings.OpenAi())["messages"]![2]!;

        Assert.Equal("why", assistant["reasoning_content"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("high", "high")]
    [InlineData("max", "xhigh")]
    [InlineData("off", "none")]
    public void OpenRouter_effort_maps_to_its_reasoning_effort(string effort, string expected)
    {
        var settings = Settings.OpenAi(ThinkingStyle.OpenRouter, effort) with { Routing = new JsonObject { ["order"] = new JsonArray("a") } };

        var body = wire.BuildRequest(new ModelRequest("s", [], [ChatMessage.UserText("q")]), settings);

        Assert.Equal(expected, body["reasoning"]!["effort"]!.GetValue<string>());
        Assert.Equal("a", body["provider"]!["order"]![0]!.GetValue<string>());
        Assert.True(body["usage"]!["include"]!.GetValue<bool>());
    }

    [Fact]
    public void An_OpenCode_plan_usage_cost_is_no_money_paid()
    {
        var body = JsonNode.Parse("""
            {"choices":[{"finish_reason":"stop","message":{"content":"ok"}}],
             "usage":{"prompt_tokens":10,"completion_tokens":2,"cost":0.004,"opencode":{"allowance":0.004}}}
            """)!.AsObject();

        var response = wire.ParseResponse(body);

        Assert.Null(response.CostUsd);
        Assert.Equal(0.004, response.PlanUsedUsd);
    }

    [Theory]
    [InlineData("""{"prompt_tokens":1000,"input_tokens_details":{"cache_hit_tokens":700}}""", 700)]
    [InlineData("""{"prompt_tokens":1000,"details":{"cache_creation_tokens":300,"inner":{"cached":600}}}""", 600)]
    [InlineData("""{"prompt_tokens":1000,"details":{"cache_write_tokens":300}}""", 0)]
    [InlineData("""{"prompt_tokens":1000,"prompt_cache_hit_tokens":0,"prompt_cache_miss_tokens":1000}""", 0)]
    [InlineData("""{"prompt_tokens":1000,"prompt_tokens_details":{"cached_tokens":0},"cache_misses":1000}""", 0)]
    [InlineData("""{"prompt_tokens":1000,"details":{"cache_miss_tokens":800}}""", 0)]
    public void Cached_tokens_are_the_named_field_even_at_zero_or_another_name_at_any_depth_but_never_writes_or_misses(string usage, long cached)
    {
        var body = JsonNode.Parse("""{"choices":[{"finish_reason":"stop","message":{"content":"ok"}}],"usage":""" + usage + "}")!.AsObject();

        Assert.Equal(cached, wire.ParseResponse(body).Usage.CacheRead);
    }

    [Fact]
    public void Response_subtracts_cached_tokens_and_keeps_cost_and_upstream()
    {
        var body = JsonNode.Parse("""
            {"id":"gen-1","provider":"Upstream",
             "choices":[{"finish_reason":"tool_calls","message":{"content":null,"reasoning":"think",
               "tool_calls":[{"id":"t1","function":{"name":"grep","arguments":"{\"pattern\":\"x\"}"}}]}}],
             "usage":{"prompt_tokens":1000,"completion_tokens":50,"prompt_tokens_details":{"cached_tokens":800},
               "completion_tokens_details":{"reasoning_tokens":20},"cost":0.0123}}
            """)!.AsObject();

        var response = wire.ParseResponse(body);

        Assert.Equal(new TokenUsage(200, 800, 0, 50, 20), response.Usage);
        Assert.Equal(0.0123, response.CostUsd);
        Assert.Equal("Upstream", response.ServedBy);
        Assert.Equal("gen-1", response.GenerationId);
        Assert.Equal(StopReason.ToolUse, response.StopReason);
        var call = Assert.Single(response.Content.OfType<ToolUseBlock>());
        Assert.Equal("x", call.Input["pattern"]!.GetValue<string>());
        Assert.Equal("think", Assert.Single(response.Content.OfType<ThinkingBlock>()).Text);
    }

    [Fact]
    public void Response_keeps_unparseable_arguments_instead_of_failing()
    {
        var body = JsonNode.Parse("""
            {"choices":[{"message":{"tool_calls":[{"id":"t1","function":{"name":"read","arguments":"{broken"}}]}}]}
            """)!.AsObject();

        var call = Assert.Single(wire.ParseResponse(body).Content.OfType<ToolUseBlock>());

        Assert.Equal("{broken", call.Input["unparsed_arguments"]!.GetValue<string>());
    }

    [Fact]
    public void No_reasoning_field_without_a_reasoning_style_and_no_empty_tools()
    {
        var body = wire.BuildRequest(new ModelRequest("sys", [], [ChatMessage.UserText("q")]), Settings.OpenAi(ThinkingStyle.None, "high"));
        var effort = wire.BuildRequest(new ModelRequest("sys", [], [ChatMessage.UserText("q")]), Settings.OpenAi(ThinkingStyle.Effort, "high"));

        Assert.Null(body["reasoning_effort"]);
        Assert.Null(body["reasoning"]);
        Assert.Null(body["tools"]);
        Assert.Equal("high", effort["reasoning_effort"]!.GetValue<string>());
    }

    [Fact]
    public void Routing_goes_out_whatever_the_reasoning_style()
    {
        var settings = Settings.OpenAi(ThinkingStyle.None) with { Routing = new JsonObject { ["order"] = new JsonArray("a") } };

        var body = wire.BuildRequest(new ModelRequest("sys", [], [ChatMessage.UserText("q")]), settings);

        Assert.Equal("a", body["provider"]!["order"]![0]!.GetValue<string>());
        Assert.True(body["usage"]!["include"]!.GetValue<bool>());
    }

    [Fact]
    public void A_failed_tool_result_says_so_in_its_text()
    {
        var request = new ModelRequest("sys", [],
        [
            ChatMessage.UserText("q"),
            new ChatMessage(ChatRole.Assistant, [new ToolUseBlock("c1", "read", [])]),
            new ChatMessage(ChatRole.User, [new ToolResultBlock("c1", "no file a.cs", true)]),
        ]);

        var tool = wire.BuildRequest(request, Settings.OpenAi())["messages"]![3]!;

        Assert.Equal("Error: no file a.cs", tool["content"]!.GetValue<string>());
    }

    [Fact]
    public void A_call_another_model_made_gets_the_signature_stand_in_on_google_s_api_only()
    {
        var request = new ModelRequest("sys", [], [ChatMessage.UserText("q"), new ChatMessage(ChatRole.Assistant, [new ToolUseBlock("c1", "read", [])])]);
        var google = Settings.OpenAi(ThinkingStyle.ReasoningEffort) with { Url = "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions" };

        var gemini = wire.BuildRequest(request, google)["messages"]![2]!["tool_calls"]![0]!;
        var openAi = wire.BuildRequest(request, Settings.OpenAi(ThinkingStyle.ReasoningEffort))["messages"]![2]!["tool_calls"]![0]!;
        var other = wire.BuildRequest(request, Settings.OpenAi(ThinkingStyle.OpenRouter) with { Url = google.Url })["messages"]![2]!["tool_calls"]![0]!;

        Assert.Equal(OpenAiWireFormat.SkipSignature, gemini[OpenAiWireFormat.ExtraContentKey]!["google"]!["thought_signature"]!.GetValue<string>());
        Assert.Null(openAi[OpenAiWireFormat.ExtraContentKey]);
        Assert.Null(other[OpenAiWireFormat.ExtraContentKey]);
    }
}
