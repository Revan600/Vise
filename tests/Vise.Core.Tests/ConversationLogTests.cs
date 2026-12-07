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

    [Fact]
    public void A_corrupted_line_before_the_end_still_fails()
    {
        var path = Path.Combine(folder, "corrupt.jsonl");
        File.WriteAllText(path, "{broken\n{\"role\":\"user\",\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}\n");

        Assert.ThrowsAny<Exception>(() => new ConversationLog(path).Load());
    }
}
