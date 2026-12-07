using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Core.Agent;

namespace Vise.Core.Tests;

public sealed class ConversationLogTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("vise-conversation-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public void Every_kind_of_block_reads_back_as_it_was_written()
    {
        var log = new ConversationLog(Path.Combine(folder, "sub", "conversation.jsonl"));
        ChatMessage[] messages =
        [
            ChatMessage.UserText("fix the discount\nplease"),
            new(ChatRole.Assistant,
            [
                new ThinkingBlock("look first", JsonNode.Parse("""{"signature":"abc"}""")),
                new ToolUseBlock("c1", "read", new JsonObject { ["path"] = "a.py", ["targets"] = new JsonArray(1, 2) }),
            ]),
            new(ChatRole.User, [new ToolResultBlock("c1", "1\tdef f():", IsError: false)]),
        ];

        foreach (var message in messages)
        {
            log.Append(message);
        }

        var back = log.Load();

        Assert.True(log.Exists);
        Assert.Equal(3, back.Count);
        Assert.Equal("fix the discount\nplease", Assert.IsType<TextBlock>(back[0].Content[0]).Text);
        var thinking = Assert.IsType<ThinkingBlock>(back[1].Content[0]);
        Assert.Equal("""{"signature":"abc"}""", thinking.ProviderData!.ToJsonString());
        var call = Assert.IsType<ToolUseBlock>(back[1].Content[1]);
        Assert.Equal(("c1", "read", """{"path":"a.py","targets":[1,2]}"""), (call.Id, call.Name, call.Input.ToJsonString()));
        Assert.Equal(ChatRole.User, back[2].Role);
        Assert.Equal("1\tdef f():", Assert.IsType<ToolResultBlock>(back[2].Content[0]).Content);
    }

    [Fact]
    public void A_missing_log_is_an_empty_conversation() => Assert.Empty(new ConversationLog(Path.Combine(folder, "none.jsonl")).Load());

    [Fact]
    public void A_truncated_final_line_is_dropped_and_adjacent_user_messages_merge()
    {
        var path = Path.Combine(folder, "cut.jsonl");
        var log = new ConversationLog(path);
        log.Append(ChatMessage.UserText("first"));
        log.Append(new ChatMessage(ChatRole.Assistant, [new ToolUseBlock("c1", "read", [])]));
        log.Append(new ChatMessage(ChatRole.User, [new ToolResultBlock("c1", "ok", IsError: false)]));
        log.Append(ChatMessage.UserText("continue"));
        File.AppendAllText(path, "{\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"te");

        var back = log.Load();

        Assert.Equal(3, back.Count);
        Assert.Equal(ChatRole.User, back[2].Role);
        Assert.Equal(2, back[2].Content.Count);
        Assert.Equal("c1", Assert.IsType<ToolResultBlock>(back[2].Content[0]).ToolUseId);
        Assert.Equal("continue", Assert.IsType<TextBlock>(back[2].Content[1]).Text);

        // Subsequent appends must still load cleanly after the truncated tail was cleaned up.
        log.Append(new ChatMessage(ChatRole.Assistant, [new TextBlock("replied")]));
        var after = log.Load();
        Assert.Equal(4, after.Count);
        Assert.Equal("replied", Assert.IsType<TextBlock>(after[3].Content[0]).Text);
    }

    private static ChatMessage Said(string text) => new(ChatRole.Assistant, [new TextBlock(text)]);

    private static IEnumerable<string> Texts(IReadOnlyList<ChatMessage> messages) =>
        messages.Select(m => string.Join("+", m.Content.OfType<TextBlock>().Select(t => t.Text)));

    [Fact]
    public void After_compactions_the_conversation_starts_at_the_last_boundary_and_the_whole_run_lists_each_message_once()
    {
        var log = new ConversationLog(Path.Combine(folder, "compacted.jsonl"));
        foreach (var message in (ChatMessage[])[ChatMessage.UserText("task"), Said("a1"), ChatMessage.UserText("r1"), Said("a2"), ChatMessage.UserText("r2")])
        {
            log.Append(message);
        }

        // The tail keeps the last turn: a2 and r2 again, after the new first message.
        var a2 = Said("a2");
        log.AppendCompaction([ChatMessage.UserText("task+notes 1"), a2, ChatMessage.UserText("r2")]);
        log.Append(Said("a3"));
        log.Append(ChatMessage.UserText("r3"));
        log.AppendCompaction([ChatMessage.UserText("task+notes 2"), Said("a3"), ChatMessage.UserText("r3")]);
        log.Append(Said("a4"));

        Assert.Equal(["task+notes 2", "a3", "r3", "a4"], Texts(log.Load()));
        Assert.Equal(["task", "a1", "r1", "a2", "r2+task+notes 1", "a3", "r3+task+notes 2", "a4"], Texts(log.LoadAll()));
    }

    [Theory]
    [InlineData(1)] // only the boundary line
    [InlineData(2)] // the boundary and the first message
    [InlineData(3)] // one tail message short
    public void A_compaction_cut_short_is_dropped_and_the_conversation_before_it_stands(int kept)
    {
        var path = Path.Combine(folder, $"short{kept}.jsonl");
        var log = new ConversationLog(path);
        foreach (var message in (ChatMessage[])[ChatMessage.UserText("task"), Said("a1"), ChatMessage.UserText("r1"), Said("a2"), ChatMessage.UserText("r2")])
        {
            log.Append(message);
        }

        var whole = File.ReadAllText(path);
        log.AppendCompaction([ChatMessage.UserText("task+notes"), Said("a2"), ChatMessage.UserText("r2")]);
        var block = File.ReadAllText(path)[whole.Length..].Split('\n');
        File.WriteAllText(path, whole + string.Concat(block.Take(kept).Select(l => l + "\n")));

        Assert.Equal(["task", "a1", "r1", "a2", "r2"], Texts(log.Load()));
        Assert.Equal(["task", "a1", "r1", "a2", "r2"], Texts(log.LoadAll()));
        Assert.Equal(whole, File.ReadAllText(path));

        // The next run goes on from the restored conversation.
        log.Append(Said("a3"));
        Assert.Equal(["task", "a1", "r1", "a2", "r2", "a3"], Texts(log.Load()));
    }

    [Fact]
    public void A_compaction_whose_last_line_is_truncated_is_dropped()
    {
        var path = Path.Combine(folder, "short-line.jsonl");
        var log = new ConversationLog(path);
        log.Append(ChatMessage.UserText("task"));
        log.Append(Said("a1"));
        log.Append(ChatMessage.UserText("r1"));
        var whole = File.ReadAllText(path);
        log.AppendCompaction([ChatMessage.UserText("task+notes"), Said("a1"), ChatMessage.UserText("r1")]);
        var text = File.ReadAllText(path);
        File.WriteAllText(path, text[..^5]);

        Assert.Equal(["task", "a1", "r1"], Texts(log.Load()));
        Assert.Equal(whole, File.ReadAllText(path));
    }

    [Fact]
    public void A_second_compaction_cut_short_leaves_the_segment_after_the_first()
    {
        var log = new ConversationLog(Path.Combine(folder, "second-short.jsonl"));
        log.Append(ChatMessage.UserText("task"));
        log.Append(Said("a1"));
        log.Append(ChatMessage.UserText("r1"));
        log.AppendCompaction([ChatMessage.UserText("task+notes 1"), Said("a1"), ChatMessage.UserText("r1")]);
        log.Append(Said("a2"));
        log.Append(ChatMessage.UserText("r2"));
        var path = log.Path;
        var whole = File.ReadAllText(path);
        File.AppendAllText(path, "{\"compaction\":{\"tail\":2}}\n");

        Assert.Equal(["task+notes 1", "a1", "r1", "a2", "r2"], Texts(log.Load()));
        Assert.Equal(["task", "a1", "r1+task+notes 1", "a2", "r2"], Texts(log.LoadAll()));
        Assert.Equal(whole, File.ReadAllText(path));
    }

    [Fact]
    public void A_log_without_compactions_loads_the_same_whole_or_current()
    {
        var log = new ConversationLog(Path.Combine(folder, "plain.jsonl"));
        log.Append(ChatMessage.UserText("task"));
        log.Append(Said("a1"));

        Assert.Equal(Texts(log.Load()), Texts(log.LoadAll()));
    }

    [Fact]
    public void Tasks_are_kept_apart_from_the_messages_and_read_back_in_order_across_compactions()
    {
        var log = new ConversationLog(Path.Combine(folder, "tasks.jsonl"));
        log.AppendTask("first task");
        log.Append(ChatMessage.UserText("first task"));
        log.Append(Said("a1"));
        log.AppendTask("go on");
        log.Append(ChatMessage.UserText("go on"));
        log.AppendCompaction([ChatMessage.UserText("first task+notes"), Said("a1"), ChatMessage.UserText("go on")]);
        log.AppendTask("and on");

        Assert.Equal(["first task", "go on", "and on"], log.LoadTasks());
        Assert.Equal(["first task+notes", "a1", "go on"], Texts(log.Load()));
        Assert.Equal(["first task", "a1", "go on+first task+notes"], Texts(log.LoadAll()));
    }

    [Fact]
    public void A_corrupted_line_before_the_end_still_fails()
    {
        var path = Path.Combine(folder, "corrupt.jsonl");
        File.WriteAllText(path, "{broken\n{\"role\":\"user\",\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}\n");

        Assert.ThrowsAny<Exception>(() => new ConversationLog(path).Load());
    }
}
