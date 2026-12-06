using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Core.Agent;

namespace Vise.Core.Tests;

public sealed class ContextTrimmerTests
{
    private static readonly HashSet<string> ReadOnly = ["read", "grep"];
    private static readonly string Big = new('x', 4000);

    // Trigger 1000 tokens, keep 1000 tokens of results; at about one token per char of the conversation.
    private static ContextTrimmer Trimmer(long min = 1) => new(new TrimSettings(1000, 1000, min), ReadOnly.Contains);

    private static ToolUseBlock Call(string id, string tool, string path) => new(id, tool, new JsonObject { ["path"] = path });

    private static List<ChatMessage> Conversation(params (ToolUseBlock Call, string Result)[] steps)
    {
        var messages = new List<ChatMessage> { ChatMessage.UserText("task") };
        foreach (var (call, result) in steps)
        {
            messages.Add(new ChatMessage(ChatRole.Assistant, [call]));
            messages.Add(new ChatMessage(ChatRole.User, [new ToolResultBlock(call.Id, result, false)]));
        }

        return messages;
    }

    private static string Result(List<ChatMessage> messages, string id) =>
        messages.SelectMany(m => m.Content).OfType<ToolResultBlock>().Single(r => r.ToolUseId == id).Content;

    [Fact]
    public void Below_the_trigger_nothing_changes()
    {
        var messages = Conversation((Call("1", "read", "a.cs"), Big), (Call("2", "read", "b.cs"), Big));

        Assert.Null(Trimmer().Trim(messages, 999, 0));
        Assert.Equal(Big, Result(messages, "1"));
    }

    [Fact]
    public void Old_reads_become_stubs_old_tests_keep_their_verdict_and_edits_and_the_newest_results_stay()
    {
        var tests = "RESULT: fail - 1 failed\n[FAIL] DiscountTests.Ten: expected 0.1\n" + Big;
        var messages = Conversation(
            (Call("1", "read", "a.cs"), Big),
            (Call("2", "edit", "a.cs"), Big),
            (Call("3", "run_tests", "x"), tests),
            (Call("4", "read", "short.cs"), "short"),
            (Call("5", "read", "b.cs"), Big));

        var outcome = Trimmer().Trim(messages, 20_000, 0)!;

        Assert.Equal(2, outcome.Results);
        Assert.True(outcome.FreedTokens > 0);
        Assert.StartsWith("trimmed 2 old tool result(s)", outcome.Text, StringComparison.Ordinal);
        Assert.StartsWith("[result elided to save context: read {\"path\":\"a.cs\"}; it was 4000 chars.", Result(messages, "1"), StringComparison.Ordinal);
        Assert.Equal(Big, Result(messages, "2"));
        Assert.Equal("[run_tests output shortened to save context; it was 4063 chars; its verdict lines:]\nRESULT: fail - 1 failed\n[FAIL] DiscountTests.Ten: expected 0.1",
            Result(messages, "3"));
        Assert.Equal("short", Result(messages, "4"));
        Assert.Equal(Big, Result(messages, "5"));
    }

    [Fact]
    public void A_result_fetched_again_after_a_trim_is_never_trimmed_again()
    {
        var trimmer = Trimmer();
        var messages = Conversation((Call("1", "read", "a.cs"), Big), (Call("2", "read", "b.cs"), Big));
        trimmer.Trim(messages, 20_000, 0);

        var again = Call("3", "read", "a.cs");
        trimmer.Called(again);
        messages.Add(new ChatMessage(ChatRole.Assistant, [again]));
        messages.Add(new ChatMessage(ChatRole.User, [new ToolResultBlock("3", Big, false)]));
        messages.AddRange(Conversation((Call("4", "grep", "c"), Big)).Skip(1));
        trimmer.Trim(messages, 20_000, 0);

        Assert.Equal(Big, Result(messages, "3"));
        Assert.StartsWith("[result elided", Result(messages, "2"), StringComparison.Ordinal);
    }

    [Fact]
    public void When_much_of_a_trim_comes_back_the_trigger_doubles()
    {
        var trimmer = Trimmer();
        var messages = Conversation((Call("1", "read", "a.cs"), Big), (Call("2", "read", "b.cs"), Big));
        trimmer.Trim(messages, 20_000, 0);
        trimmer.Called(Call("3", "read", "a.cs"));

        var outcome = trimmer.Trim(messages, 1500, 0)!;

        Assert.Equal(0, outcome.Results);
        Assert.Equal("trim trigger raised from 1000 to 2000 tokens: 1 of 1 trimmed results were fetched again", outcome.Raised);
    }

    [Fact]
    public void A_trim_that_frees_less_than_the_least_is_not_made()
    {
        var messages = Conversation((Call("1", "read", "a.cs"), Big), (Call("2", "read", "b.cs"), Big));

        Assert.Null(Trimmer(min: 50_000).Trim(messages, 60_000, 0));
        Assert.Equal(Big, Result(messages, "1"));
    }
}
