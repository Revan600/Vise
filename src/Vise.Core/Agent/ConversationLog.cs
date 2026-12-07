using System.Text.Json;
using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;

namespace Vise.Core.Agent;

/// <summary>
/// A run's conversation, one message per line, appended as it grows: a later run of the same session can take it up
/// where it stopped. Provider data (reasoning signatures) is kept so the provider accepts the history back. A compaction
/// is a boundary line followed by the compacted conversation; nothing before it is rewritten.
/// </summary>
public sealed class ConversationLog(string path)
{
    private const string CompactionKey = "compaction";
    private const string TailKey = "tail";
    private const string TaskKey = "task";

    public string Path { get; } = path;

    public bool Exists => File.Exists(Path);

    /// <summary>The conversation as it stands: the messages after the last compaction.</summary>
    public IReadOnlyList<ChatMessage> Load() => Read().Current;

    /// <summary>
    /// Every message of the run across compactions, each once: a compacted conversation's first message, but not its tail
    /// again (the tail repeats messages written before the boundary).
    /// </summary>
    public IReadOnlyList<ChatMessage> LoadAll() => Read().All;

    /// <summary>The task of every run of the work, in order: a compaction carries them all, not only the first.</summary>
    public IReadOnlyList<string> LoadTasks() => Read().Tasks;

    /// <summary>A run's task, kept apart from the messages (which merge it into the turn before when that is the user's).</summary>
    public void AppendTask(string task)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.AppendAllText(Path, new JsonObject { [TaskKey] = task }.ToJsonString() + "\n");
    }

    /// <summary>A compaction: the boundary, then the compacted conversation (its first message and the tail it kept).</summary>
    public void AppendCompaction(IReadOnlyList<ChatMessage> conversation)
    {
        var text = new System.Text.StringBuilder();
        text.Append(new JsonObject { [CompactionKey] = new JsonObject { [TailKey] = Math.Max(0, conversation.Count - 1) } }.ToJsonString()).Append('\n');
        foreach (var message in conversation)
        {
            text.Append(ToJson(message).ToJsonString()).Append('\n');
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        File.AppendAllText(Path, text.ToString());
    }

    private (List<ChatMessage> Current, List<ChatMessage> All, List<string> Tasks) Read()
    {
        if (!Exists)
        {
            return ([], [], []);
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
        var all = new List<ChatMessage>(lines.Count);
        var tasks = new List<string>();
        // After a boundary: the compacted first message is new, then this many messages repeat earlier ones.
        var repeated = 0;
        var first = false;
        var truncated = false;
        // The last boundary and what the log held before it: a compaction cut short (fewer than its 1 + tail messages
        // written) is dropped, and the conversation before it stands.
        var boundaryLine = -1;
        var expected = 0;
        var written = 0;
        List<ChatMessage> before = [];
        var allBefore = 0;
        ChatMessage? allLast = null;
        for (var i = 0; i < lines.Count; i++)
        {
            ChatMessage parsed;
            try
            {
                var json = JsonNode.Parse(lines[i])?.AsObject() ?? throw new JsonException("expected a JSON object");
                if (json[CompactionKey] is JsonObject boundary)
                {
                    before = messages;
                    allBefore = all.Count;
                    allLast = all.Count > 0 ? all[^1] : null;
                    boundaryLine = i;
                    messages = new List<ChatMessage>();
                    repeated = boundary[TailKey]?.GetValue<int>() ?? 0;
                    expected = repeated + 1;
                    written = 0;
                    first = true;
                    continue;
                }

                if (json[TaskKey] is JsonValue task)
                {
                    tasks.Add(task.GetValue<string>());
                    continue;
                }

                parsed = FromJson(json);
            }
            catch (Exception e) when (i == lines.Count - 1 && e is JsonException or InvalidOperationException or NullReferenceException)
            {
                // Power loss mid-append can leave the final line truncated; earlier messages are intact.
                truncated = true;
                break;
            }

            Add(messages, parsed);
            written++;
            if (first)
            {
                first = false;
            }
            else if (repeated > 0)
            {
                repeated--;
                continue;
            }

            Add(all, parsed);
        }

        if (boundaryLine >= 0 && written < expected)
        {
            // Power loss mid-compaction: AppendCompaction writes the whole block at once, so a short block is the end.
            messages = before;
            all.RemoveRange(allBefore, all.Count - allBefore);
            if (allLast is not null)
            {
                all[^1] = allLast;
            }

            Rewrite(lines.Take(boundaryLine));
        }
        else if (truncated || (text.Length > 0 && !text.EndsWith('\n')))
        {
            Rewrite(truncated ? lines.Take(lines.Count - 1) : lines);
        }

        return (messages, all, tasks);
    }

    // Adjacent user messages (an interrupted run's results and the next task) are one turn.
    private static void Add(List<ChatMessage> messages, ChatMessage message)
    {
        if (messages.Count > 0 && message.Role == ChatRole.User && messages[^1].Role == ChatRole.User)
        {
            messages[^1] = new ChatMessage(ChatRole.User, [.. messages[^1].Content, .. message.Content]);
            return;
        }

        messages.Add(message);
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
