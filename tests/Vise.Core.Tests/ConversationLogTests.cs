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
}
