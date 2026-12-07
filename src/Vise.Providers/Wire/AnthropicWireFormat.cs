using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Config.Providers;

namespace Vise.Providers.Wire;

/// <summary>Anthropic Messages, also served by DeepSeek and Z.ai.</summary>
internal sealed class AnthropicWireFormat : IWireFormat
{
    // DeepSeek in thinking mode refuses an assistant turn with tool calls but no thinking block,
    // which is what a turn made by another model looks like.
    internal const string StandInThinking = "(this step was made by another model; its reasoning is not available)";

    public JsonObject BuildRequest(ModelRequest request, ProviderSettings settings)
    {
        settings = settings with { Thinking = ThinkingStyles.Of(settings) };
        var needsThinking = settings.Thinking == ThinkingStyle.Effort && settings.Effort != "off";
        var messages = new JsonArray(request.Messages.Select(m => (JsonNode)Message(m, needsThinking)).ToArray());
        var body = new JsonObject
        {
            ["model"] = settings.Model,
            ["max_tokens"] = settings.MaxTokens,
            ["system"] = settings.PromptCache
                ? new JsonArray(new JsonObject { ["type"] = "text", ["text"] = request.System, ["cache_control"] = Ephemeral() })
                : request.System,
            ["messages"] = messages,
        };
        // An empty tools list is refused by some servers; none is the same request.
        if (request.Tools.Count > 0)
        {
            body["tools"] = new JsonArray(request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["name"] = t.Name,
                ["description"] = t.Description,
                ["input_schema"] = t.InputSchema.DeepClone(),
            }).ToArray());
            if (request.NoToolCalls)
            {
                body["tool_choice"] = new JsonObject { ["type"] = "none" };
            }
        }

        // The conversation up to the newest message is the prefix the next request repeats.
        if (settings.PromptCache && messages.LastOrDefault()?["content"] is JsonArray { Count: > 0 } last && last[^1] is JsonObject newest)
        {
            newest["cache_control"] = Ephemeral();
        }

        ApplyThinking(body, settings);
        return body;
    }

    public void Authenticate(HttpRequestMessage message, string apiKey, ProviderSettings settings)
    {
        if (settings.Bearer)
        {
            message.Headers.Authorization = new("Bearer", apiKey);
        }

        message.Headers.Add("x-api-key", apiKey);
        message.Headers.Add("anthropic-version", "2023-06-01");
    }

    public string? Fault(JsonObject body) => null;

    public ModelResponse ParseResponse(JsonObject body)
    {
        var content = new List<ContentBlock>();
        foreach (var block in body["content"] as JsonArray ?? [])
        {
            switch (block?["type"]?.GetValue<string>())
            {
                case "text":
                    content.Add(new TextBlock(block["text"]?.GetValue<string>() ?? ""));
                    break;
                case "thinking":
                    content.Add(new ThinkingBlock(block["thinking"]?.GetValue<string>() ?? "", block.DeepClone()));
                    break;
                case "redacted_thinking":
                    // Encrypted reasoning: no text, but the API wants it back with the tool calls it led to.
                    content.Add(new ThinkingBlock("", block.DeepClone()));
                    break;
                case "tool_use":
                    content.Add(new ToolUseBlock(
                        block["id"]!.GetValue<string>(),
                        block["name"]!.GetValue<string>(),
                        block["input"] as JsonObject is { } input ? (JsonObject)input.DeepClone() : []));
                    break;
            }
        }

        var usage = body["usage"] as JsonObject;
        var stop = body["stop_reason"]?.GetValue<string>() switch
        {
            "tool_use" => StopReason.ToolUse,
            "max_tokens" => StopReason.MaxTokens,
            _ => StopReason.EndTurn,
        };
        return new ModelResponse(
            content,
            stop,
            new TokenUsage(
                Json.Long(usage, "input_tokens"),
                Json.Long(usage, "cache_read_input_tokens"),
                Json.Long(usage, "cache_creation_input_tokens"),
                Json.Long(usage, "output_tokens"),
                0),
            CostUsd: null,
            ServedBy: null,
            GenerationId: body["id"]?.GetValue<string>());
    }

    private static JsonObject Message(ChatMessage message, bool needsThinking)
    {
        var blocks = new JsonArray();
        if (needsThinking && message.Role == ChatRole.Assistant
            && message.Content.Any(b => b is ToolUseBlock) && !message.Content.Any(b => b is ThinkingBlock))
        {
            blocks.Add((JsonNode)new JsonObject { ["type"] = "thinking", ["thinking"] = StandInThinking });
        }

        foreach (var block in message.Content)
        {
            blocks.Add((JsonNode)(block switch
            {
                TextBlock t => new JsonObject { ["type"] = "text", ["text"] = t.Text },
                ThinkingBlock { ProviderData: JsonObject original } when original["type"]?.GetValue<string>() is "thinking" or "redacted_thinking" => original.DeepClone(),
                ThinkingBlock t => new JsonObject { ["type"] = "thinking", ["thinking"] = t.Text },
                ToolUseBlock u => new JsonObject { ["type"] = "tool_use", ["id"] = u.Id, ["name"] = u.Name, ["input"] = u.Input.DeepClone() },
                ToolResultBlock r => new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = r.ToolUseId,
                    ["content"] = r.Content,
                    ["is_error"] = r.IsError,
                },
                _ => throw new NotSupportedException(block.GetType().Name),
            }));
        }

        return new JsonObject { ["role"] = message.Role == ChatRole.User ? "user" : "assistant", ["content"] = blocks };
    }

    private static JsonObject Ephemeral() => new() { ["type"] = "ephemeral" };

    /// <summary>The smallest thinking budget the Anthropic API takes.</summary>
    internal const int MinBudget = 1_024;

    // None sends nothing: a model without extended thinking refuses the field. Effort "off" asks for none in so many words.
    // Effort is DeepSeek's form (thinking enabled with output_config.effort), Budget Z.ai's and Anthropic's; a budget stays
    // below max_tokens, as the API requires.
    private static void ApplyThinking(JsonObject body, ProviderSettings settings)
    {
        if (settings.Thinking == ThinkingStyle.None)
        {
            return;
        }

        if (settings.Thinking == ThinkingStyle.Adaptive)
        {
            // Current Claude models refuse disabled thinking: off is the lowest effort, the thinking left to the model.
            if (settings.Effort != "off")
            {
                body["thinking"] = new JsonObject { ["type"] = "adaptive" };
            }

            body["output_config"] = new JsonObject { ["effort"] = settings.Effort is "off" ? "low" : settings.Effort };
            return;
        }

        if (settings.Effort == "off")
        {
            body["thinking"] = new JsonObject { ["type"] = "disabled" };
        }
        else if (settings.Thinking == ThinkingStyle.Budget)
        {
            var wanted = settings.Effort switch { "low" => 4_000, "max" => 32_000, _ => 16_000 };
            var budget = Math.Min(wanted, settings.MaxTokens - 1);
            if (budget < MinBudget)
            {
                throw new Config.ConfigException(
                    $"provider '{settings.Name}': maxTokens {settings.MaxTokens} leaves no thinking budget (it needs more than {MinBudget}); raise maxTokens or use thinking none");
            }

            body["thinking"] = new JsonObject { ["type"] = "enabled", ["budget_tokens"] = budget };
        }
        else
        {
            body["thinking"] = new JsonObject { ["type"] = "enabled" };
            body["output_config"] = new JsonObject { ["effort"] = settings.Effort };
        }
    }
}
