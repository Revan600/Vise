using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Core.Agent;

namespace Vise.Core.Tests;

public sealed class CompactionTests
{
    private const string Notes = """
        ## Plan
        1. done
        ## Facts
        - a.cs:10 holds the rule
        ## Cause
        the rule
        ## Dead ends
        - none
        ## Decisions
        - keep it small
        ## Open questions
        - none
        ## Next step
        edit a.cs
        """;

    private static List<ChatMessage> Conversation(int steps, string reasoning = "")
    {
        var messages = new List<ChatMessage> { ChatMessage.UserText("task") };
        for (var i = 1; i <= steps; i++)
        {
            List<ContentBlock> turn = reasoning.Length > 0 ? [new ThinkingBlock(reasoning, new JsonObject { ["sig"] = i })] : [];
            turn.Add(new ToolUseBlock($"c{i}", "read", new JsonObject { ["path"] = $"f{i}.cs" }, new JsonObject { ["sig"] = i }));
            messages.Add(new ChatMessage(ChatRole.Assistant, turn));
            messages.Add(new ChatMessage(ChatRole.User, [new ToolResultBlock($"c{i}", new string('x', 100), false)]));
        }

        return messages;
    }

    [Fact]
    public void Notes_with_every_section_have_no_problems_and_a_missing_section_is_named()
    {
        Assert.Empty(Compaction.Problems(Notes));
        Assert.Equal(["no section Dead ends"], Compaction.Problems(Notes.Replace("## Dead ends", "Dead ends:", StringComparison.Ordinal)));
        Assert.Equal(["empty"], Compaction.Problems("  "));
    }

    [Fact]
    public void Notes_far_over_the_word_limit_are_a_soft_problem_and_at_the_limit_none()
    {
        var atLimit = Notes + " " + string.Join(' ', Enumerable.Repeat("w", Compaction.MaxWords * 6 / 5 - Compaction.Words(Notes)));
        var over = atLimit + " w";

        Assert.Empty(Compaction.Problems(atLimit));
        var problem = Assert.Single(Compaction.Problems(over));
        Assert.True(Compaction.Soft(problem));
        Assert.False(Compaction.Soft("no section Plan"));
        Assert.True(Compaction.Soft(Compaction.CalledPrefix + "read"));
    }

    [Fact]
    public void Notes_come_from_the_text_or_else_from_reasoning_that_holds_every_section()
    {
        Assert.Equal((Notes.Trim(), "text"), Compaction.PickNotes(Notes, "thinking"));
        Assert.Equal((Notes.Trim(), "reasoning"), Compaction.PickNotes("", "Let me write the notes.\n" + Notes));
        Assert.Equal(("", "none"), Compaction.PickNotes("", "## Plan\nonly a plan"));
        Assert.Equal(("", "none"), Compaction.PickNotes(" ", ""));
    }

    [Fact]
    public void A_cut_at_a_step_ends_with_that_step_and_its_results()
    {
        var messages = Conversation(3);

        var cut = Compaction.CutAtStep(messages, 2);

        Assert.Equal(5, cut.Count);
        Assert.Equal("c2", Assert.IsType<ToolResultBlock>(Assert.Single(cut[^1].Content)).ToolUseId);
        Assert.Equal(messages.Count, Compaction.CutAtStep(messages, 9).Count);
    }

    [Fact]
    public void The_instruction_joins_the_last_results_turn_and_a_model_turn_at_the_end_gets_its_own()
    {
        var messages = Conversation(2);

        var request = Compaction.WithInstruction(messages);
        var afterAnswer = Compaction.WithInstruction([.. messages, new ChatMessage(ChatRole.Assistant, [new TextBlock("thinking aloud")])]);

        Assert.Equal(messages.Count, request.Count);
        Assert.Equal(Compaction.Instruction, Assert.IsType<TextBlock>(request[^1].Content[^1]).Text);
        Assert.Single(messages[^1].Content);
        Assert.Equal(ChatRole.User, afterAnswer[^1].Role);
        Assert.Equal(Compaction.Instruction, Assert.IsType<TextBlock>(Assert.Single(afterAnswer[^1].Content)).Text);
    }

    [Fact]
    public void The_tail_starts_at_a_model_turn_and_shrinks_to_fit_but_keeps_one_turn()
    {
        var messages = Conversation(5);
        var turnChars = ContextTrimmer.Chars(messages.Skip(messages.Count - 2));

        Assert.Equal(messages.Count - 8, Compaction.TailStart(messages, 4, long.MaxValue));
        Assert.Equal(messages.Count - 4, Compaction.TailStart(messages, 4, 2 * turnChars));
        Assert.Equal(messages.Count - 2, Compaction.TailStart(messages, 4, 1));
        Assert.Equal(1, Compaction.TailStart(messages, 9, long.MaxValue));
        Assert.Equal(-1, Compaction.TailStart([ChatMessage.UserText("task")], 4, long.MaxValue));
    }

    [Fact]
    public void The_rebuilt_conversation_has_the_task_and_package_first_then_the_tail_with_roles_alternating()
    {
        var messages = Conversation(4, reasoning: "because");
        var tail = Compaction.TailStart(messages, 2, long.MaxValue);
        var package = Compaction.Package(4, 1, "STATE", Notes, 2);

        var rebuilt = Compaction.Rebuild(Compaction.Tasks(messages), package, messages, tail, keepReasoning: true);

        Assert.Equal(["task", package], rebuilt[0].Content.OfType<TextBlock>().Select(t => t.Text));
        Assert.Equal(5, rebuilt.Count);
        Assert.All(rebuilt.Select((m, i) => (m, i)), x => Assert.Equal(x.i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, x.m.Role));
        Assert.Same(messages[tail], rebuilt[1]);
        Assert.Equal(["task"], Compaction.Tasks(rebuilt));
    }

    [Fact]
    public void Without_reasoning_the_tail_drops_thinking_and_call_data_and_a_turn_of_only_thinking_says_so()
    {
        var messages = Conversation(2, reasoning: "because");
        messages.Add(new ChatMessage(ChatRole.Assistant, [new ThinkingBlock("only thought")]));
        messages.Add(ChatMessage.UserText("nudge"));

        var rebuilt = Compaction.Rebuild(["task"], "package", messages, 1, keepReasoning: false);

        Assert.DoesNotContain(rebuilt.SelectMany(m => m.Content), b => b is ThinkingBlock);
        Assert.All(rebuilt.SelectMany(m => m.Content).OfType<ToolUseBlock>(), u => Assert.Null(u.ProviderData));
        Assert.Equal(Compaction.ReasoningDropped, Assert.IsType<TextBlock>(Assert.Single(rebuilt[^2].Content)).Text);
        Assert.NotNull(Assert.IsType<ThinkingBlock>(messages[1].Content[0]).ProviderData);
    }

    [Fact]
    public void A_tail_that_does_not_start_at_a_model_turn_is_refused()
    {
        var messages = Conversation(2);

        Assert.Throws<ArgumentOutOfRangeException>(() => Compaction.Rebuild(["task"], "p", messages, 2, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => Compaction.Rebuild(["task"], "p", messages, 0, true));
    }
}
