using System.Text.Json;
using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;

namespace Vise.Core.Agent;

/// <summary>
/// A run's conversation, one message per line, appended as it grows: a later run of the same session can take it up
/// where it stopped. Provider data (reasoning signatures) is kept so the provider accepts the history back.
/// </summary>
public sealed class ConversationLog(string path)
{
    public string Path { get; } = path;

    public bool Exists => File.Exists(Path);

    public IReadOnlyList<ChatMessage> Load()
    {
        if (!Exists)
        {
            return [];
        }

        var text = File.ReadAllText(Path);
        var lines = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length > 0)
            {
                lines.Add(line);
            }
        }

        var messages = new List<ChatMessage>(lines.Count);
        var truncated = false;
        for (var i = 0; i < lines.Count; i++)
        {
            ChatMessage parsed;
            try
            {
                parsed = FromJson(JsonNode.Parse(lines[i])?.AsObject() ?? throw new JsonException("expected a JSON object"));
            }
            catch (Exception e) when (i == lines.Count - 1 && e is JsonException or InvalidOperationException or NullReferenceException)
            {
                // Power loss mid-append can leave the final line truncated; earlier messages are intact.
                truncated = true;
                break;
            }

            if (messages.Count > 0 && parsed.Role == ChatRole.User && messages[^1].Role == ChatRole.User)
            {
                messages[^1] = new ChatMessage(ChatRole.User, [.. messages[^1].Content, .. parsed.Content]);
                continue;
            }

            messages.Add(parsed);
        }

        if (truncated || (text.Length > 0 && !text.EndsWith('\n')))
        {
            Rewrite(truncated ? lines.Take(lines.Count - 1) : lines);
        }

        return messages;
    }

    public void Append(ChatMessage message)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.AppendAllText(Path, ToJson(message).ToJsonString() + "\n");
    }

    private void Rewrite(IEnumerable<string> lines)
    {
        var temp = Path + ".tmp";
        File.WriteAllText(temp, string.Concat(lines.Select(l => l + "\n")));
        File.Move(temp, Path, overwrite: true);
    }

    private static JsonObject ToJson(ChatMessage message) => new()
    {
        ["role"] = message.Role == ChatRole.User ? "user" : "assistant",
        ["content"] = new JsonArray([.. message.Content.Select(Block)]),
    };

    private static JsonNode Block(ContentBlock block) => block switch
    {
        TextBlock t => new JsonObject { ["type"] = "text", ["text"] = t.Text },
        ThinkingBlock t => new JsonObject { ["type"] = "thinking", ["text"] = t.Text, ["data"] = t.ProviderData?.DeepClone() },
        ToolUseBlock u => new JsonObject { ["type"] = "tool_use", ["id"] = u.Id, ["name"] = u.Name, ["input"] = u.Input.DeepClone(), ["data"] = u.ProviderData?.DeepClone() },
        ToolResultBlock r => new JsonObject { ["type"] = "tool_result", ["id"] = r.ToolUseId, ["content"] = r.Content, ["error"] = r.IsError },
        _ => throw new JsonException($"unknown content block {block.GetType().Name}"),
    };

    private static ChatMessage FromJson(JsonObject json) => new(
        json["role"]?.GetValue<string>() == "user" ? ChatRole.User : ChatRole.Assistant,
        [.. (json["content"] as JsonArray ?? []).OfType<JsonObject>().Select(FromBlock)]);

    private static ContentBlock FromBlock(JsonObject b) => b["type"]?.GetValue<string>() switch
    {
        "text" => new TextBlock(b["text"]!.GetValue<string>()),
        "thinking" => new ThinkingBlock(b["text"]!.GetValue<string>(), b["data"]?.DeepClone()),
        "tool_use" => new ToolUseBlock(b["id"]!.GetValue<string>(), b["name"]!.GetValue<string>(), b["input"]!.DeepClone().AsObject(), b["data"]?.DeepClone()),
        "tool_result" => new ToolResultBlock(b["id"]!.GetValue<string>(), b["content"]!.GetValue<string>(), b["error"]!.GetValue<bool>()),
        var other => throw new JsonException($"unknown content block type '{other}'"),
    };
}
