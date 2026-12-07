using System.Text.Json;
using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Config.Providers;

namespace Vise.Providers.Wire;

/// <summary>OpenAI chat completions, as served by OpenRouter, OpenCode, Gemini and local servers.</summary>
internal sealed class OpenAiWireFormat : IWireFormat
{
    // Keys of a thinking block's provider data: what the provider needs back on the assistant message.
    internal const string ReasoningDetailsKey = "reasoning_details";
    internal const string ExtraContentKey = "extra_content";

    // Gemini's documented stand-in for the thought signature of a call another model made.
    internal const string SkipSignature = "skip_thought_signature_validator";

    // Special tokens of DeepSeek's tool-call templates, which plain text never holds: an upstream that fails to parse a
    // call hands them back as the reply's text.
    private static readonly string[] CallMarkup = ["<｜DSML｜", "<｜tool▁calls▁begin｜>", "<｜tool▁call▁begin｜>"];

    public JsonObject BuildRequest(ModelRequest request, ProviderSettings settings)
    {
        settings = settings with { Thinking = ThinkingStyles.Of(settings) };
        var messages = new JsonArray((JsonNode)new JsonObject { ["role"] = "system", ["content"] = request.System });
        // Google's API only: other servers that take reasoning_effort know no thought signatures and may refuse the field.
        var standIn = settings.Thinking == ThinkingStyle.ReasoningEffort && IsGoogle(settings.Url) ? SkipSignature : null;
        foreach (var message in request.Messages)
        {
            foreach (var wire in Messages(message, standIn))
            {
                messages.Add((JsonNode)wire);
            }
        }

        var body = new JsonObject
        {
            ["model"] = settings.Model,
            ["max_tokens"] = settings.MaxTokens,
            ["messages"] = messages,
            ["stream"] = false,
        };
        // OpenAI refuses an empty tools list; none is the same request.
        if (request.Tools.Count > 0)
        {
            body["tools"] = new JsonArray(request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = t.Name,
                    ["description"] = t.Description,
                    ["parameters"] = t.InputSchema.DeepClone(),
                },
            }).ToArray());
            if (request.NoToolCalls)
            {
                body["tool_choice"] = "none";
            }
        }
        ApplyReasoning(body, settings);
        return body;
    }

    public void Authenticate(HttpRequestMessage message, string apiKey, ProviderSettings settings) =>
        message.Headers.Authorization = new("Bearer", apiKey);

    public string? Fault(JsonObject body)
    {
        var message = ((body["choices"] as JsonArray)?.FirstOrDefault() as JsonObject)?["message"] as JsonObject;
        if (message?["tool_calls"] is JsonArray { Count: > 0 } || message?["content"]?.ToString() is not { } content)
        {
            return null;
        }

        return CallMarkup.FirstOrDefault(m => content.Contains(m, StringComparison.Ordinal)) is { } marker
            ? $"a tool call left as text ({marker}), not as a call"
            : null;
    }

    public ModelResponse ParseResponse(JsonObject body)
    {
        var choice = (body["choices"] as JsonArray)?.FirstOrDefault() as JsonObject ?? [];
        var message = choice["message"] as JsonObject ?? [];
        var content = new List<ContentBlock>();

        var reasoning = message["reasoning_content"]?.ToString() ?? message["reasoning"]?.ToString() ?? "";
        var carried = new JsonObject();
        if (message[ReasoningDetailsKey] is JsonArray { Count: > 0 } details)
        {
            carried[ReasoningDetailsKey] = details.DeepClone();
        }

        if (message[ExtraContentKey] is { } extra)
        {
            carried[ExtraContentKey] = extra.DeepClone();
        }

        if (reasoning.Length > 0 || carried.Count > 0)
        {
            content.Add(new ThinkingBlock(reasoning, carried.Count > 0 ? carried : null));
        }

        if (message["content"]?.ToString() is { Length: > 0 } text)
        {
            content.Add(new TextBlock(text));
        }

        foreach (var call in message["tool_calls"] as JsonArray ?? [])
        {
            var function = call?["function"];
            content.Add(new ToolUseBlock(
                call?["id"]?.ToString() ?? "call_" + Guid.NewGuid().ToString("N")[..12],
                function?["name"]?.ToString() ?? "",
                Arguments(function?["arguments"]?.ToString()),
                call?[ExtraContentKey]?.DeepClone()));
        }

        var usage = body["usage"] as JsonObject;
        var prompt = Json.Long(usage, "prompt_tokens");
        var cached = CachedTokens(usage);
        var stop = choice["finish_reason"]?.ToString() switch
        {
            "tool_calls" => StopReason.ToolUse,
            "length" => StopReason.MaxTokens,
            _ => content.Any(b => b is ToolUseBlock) ? StopReason.ToolUse : StopReason.EndTurn,
        };
        return new ModelResponse(
            content,
            stop,
            new TokenUsage(
                Math.Max(0, prompt - cached),
                cached,
                0,
                Json.Long(usage, "completion_tokens"),
                Json.Long(usage?["completion_tokens_details"], "reasoning_tokens")),
            // OpenCode's plans count a request against the plan's allowance; its usage.cost is no money paid.
            usage?["opencode"] is null ? Json.Double(usage, "cost") : null,
            body["provider"]?.ToString(),
            body["id"]?.ToString(),
            Json.Double(usage?["opencode"], "allowance"));
    }

    private static IEnumerable<JsonObject> Messages(ChatMessage message, string? standIn)
    {
        if (message.Role == ChatRole.Assistant)
        {
            yield return AssistantMessage(message, standIn);
            yield break;
        }

        var text = "";
        foreach (var block in message.Content)
        {
            switch (block)
            {
                case ToolResultBlock result:
                    // The format has no error flag: the text says it.
                    yield return new JsonObject
                    {
                        ["role"] = "tool", ["tool_call_id"] = result.ToolUseId,
                        ["content"] = result.IsError && !result.Content.StartsWith(ErrorPrefix, StringComparison.Ordinal) ? ErrorPrefix + result.Content : result.Content,
                    };
                    break;
                case TextBlock t:
                    text += t.Text;
                    break;
            }
        }

        if (text.Length > 0)
        {
            yield return new JsonObject { ["role"] = "user", ["content"] = text };
        }
    }

    internal const string ErrorPrefix = "Error: ";

    private static bool IsGoogle(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Host == "googleapis.com" || uri.Host.EndsWith(".googleapis.com", StringComparison.OrdinalIgnoreCase));

    private static JsonObject AssistantMessage(ChatMessage message, string? standIn)
    {
        var text = string.Concat(message.Content.OfType<TextBlock>().Select(t => t.Text));
        var wire = new JsonObject { ["role"] = "assistant", ["content"] = text.Length > 0 ? text : null };
        if (message.Content.OfType<ThinkingBlock>().FirstOrDefault() is { } thinking)
        {
            // OpenRouter wants its reasoning details back as they came; other APIs take the text.
            if (thinking.ProviderData?[ReasoningDetailsKey] is { } details)
            {
                wire[ReasoningDetailsKey] = details.DeepClone();
            }
            else if (thinking.Text.Length > 0)
            {
                wire["reasoning_content"] = thinking.Text;
            }

            if (thinking.ProviderData?[ExtraContentKey] is { } extra)
            {
                wire[ExtraContentKey] = extra.DeepClone();
            }
        }

        var calls = message.Content.OfType<ToolUseBlock>().Select(u =>
        {
            var call = new JsonObject
            {
                ["id"] = u.Id,
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = u.Name, ["arguments"] = u.Input.ToJsonString() },
            };
            if (u.ProviderData is { } data)
            {
                call[ExtraContentKey] = data.DeepClone();
            }
            else if (standIn is not null)
            {
                call[ExtraContentKey] = new JsonObject { ["google"] = new JsonObject { ["thought_signature"] = standIn } };
            }

            return (JsonNode)call;
        }).ToArray();
        if (calls.Length > 0)
        {
            wire["tool_calls"] = new JsonArray(calls);
        }

        return wire;
    }

    private static JsonObject Arguments(string? raw)
    {
        try
        {
            return JsonNode.Parse(raw is { Length: > 0 } ? raw : "{}") as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return new JsonObject { ["unparsed_arguments"] = raw };
        }
    }

    // Providers name cached prompt tokens differently.
    private static long CachedTokens(JsonObject? usage)
    {
        if (usage is null)
        {
            return 0;
        }

        // A field a provider names for it holds, 0 included: a cold DeepSeek prompt says hit 0 and miss N.
        if (usage["prompt_tokens_details"]?["cached_tokens"] is JsonValue)
        {
            return Json.Long(usage["prompt_tokens_details"], "cached_tokens");
        }

        if (usage["prompt_cache_hit_tokens"] is JsonValue)
        {
            return Json.Long(usage, "prompt_cache_hit_tokens");
        }

        return CachedAnywhere(usage);
    }

    // A cached-token count under another name, at any depth: the first number whose name says cache, and not a cache write
    // or a miss.
    private static long CachedAnywhere(JsonObject usage)
    {
        foreach (var (name, value) in usage)
        {
            if (value is JsonValue && name.Contains("cache", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("creation", StringComparison.OrdinalIgnoreCase) && !name.Contains("write", StringComparison.OrdinalIgnoreCase)
                && !name.Contains("miss", StringComparison.OrdinalIgnoreCase)
                && Json.Long(usage, name) is > 0 and var any)
            {
                return any;
            }

            if (value is JsonObject inner && CachedAnywhere(inner) is > 0 and var nested)
            {
                return nested;
            }
        }

        return 0;
    }

    // None asks for nothing: a plain chat model refuses reasoning fields. Effort and Budget, meant for Anthropic-style
    // servers, ask an OpenAI-style one to reason deeper at high effort (OpenCode Go's GLM and DeepSeek).
    private static void ApplyReasoning(JsonObject body, ProviderSettings settings)
    {
        // Routing is the project's explicit wish for OpenRouter's upstream, whatever the reasoning style.
        if (settings.Routing is not null)
        {
            body["provider"] = settings.Routing.DeepClone();
        }

        if (settings.Thinking == ThinkingStyle.OpenRouter || settings.Routing is not null)
        {
            body["usage"] = new JsonObject { ["include"] = true };
        }

        switch (settings.Thinking)
        {
            case ThinkingStyle.None:
                break;
            case ThinkingStyle.OpenRouter:
                body["reasoning"] = new JsonObject
                {
                    ["effort"] = settings.Effort switch { "off" => "none", "low" => "low", "medium" => "medium", "max" => "xhigh", _ => "high" },
                };
                break;
            case ThinkingStyle.ReasoningEffort:
                body["reasoning_effort"] = settings.Effort switch { "max" => "xhigh", "high" => "high", "off" or "low" => "low", _ => "medium" };
                break;
            // The values every server that takes reasoning_effort knows; max goes as high, off as nothing.
            case ThinkingStyle.Standard:
                if (settings.Effort is not "off")
                {
                    body["reasoning_effort"] = settings.Effort switch { "low" => "low", "medium" => "medium", _ => "high" };
                }

                break;
            default:
                if (settings.Effort is "high" or "max")
                {
                    body["reasoning_effort"] = "high";
                }

                break;
        }
    }
}
