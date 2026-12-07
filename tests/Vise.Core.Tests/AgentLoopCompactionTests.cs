using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Events;
using Vise.Abstractions.Models;
using Vise.Abstractions.Tools;
using Vise.Contracts.Events;
using Vise.Core.Agent;

namespace Vise.Core.Tests;

public sealed class AgentLoopCompactionTests
{
    // A window of 100k with 10k for the answer: a compaction starts when the prompt and the answer fill 95%, at 85k.
    private const long Window = 100_000;
    private const long Start = 85_000;

    private const string Notes = """
        ## Plan
        1. find the rule - done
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

    private sealed class ScriptedModel(long window, params ModelResponse[] replies) : IModelClient
    {
        public List<ModelRequest> Requests { get; } = [];

        public Action<int>? BeforeRequest { get; set; }

        public string Provider => "scripted";

        public string Model => "m";

        public long WindowTokens => window;

        public long MaxOutputTokens => 10_000;

        public Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request with { Messages = [.. request.Messages] });
            BeforeRequest?.Invoke(Requests.Count);
            return Task.FromResult(replies[Math.Min(Requests.Count - 1, replies.Length - 1)]);
        }
    }

    private sealed class LookTool : ITool
    {
        private int calls;

        public ToolSchema Schema { get; } = new("look", "Look.", []);

        public ToolAccess Access => ToolAccess.Read;

        // Each answer differs, so none is a repeat the loop would point back to.
        public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken) =>
            Task.FromResult(ToolOutcome.Ok(new string((char)('a' + calls++), 2_000)));
    }

    private sealed class Tools(params ITool[] tools) : IToolSet
    {
        public IReadOnlyList<ToolSchema> Schemas => [.. tools.Select(t => t.Schema)];

        public ITool? Find(string name) => tools.FirstOrDefault(t => t.Schema.Name == name);
    }

    private sealed class Journal : IEventSink
    {
        public List<RunEvent> Events { get; } = [];

        public void Write(RunEvent runEvent) => Events.Add(runEvent);
    }

    private static ModelResponse Calls(string id, long prompt) =>
        new([new ToolUseBlock(id, "look", [])], StopReason.ToolUse, new TokenUsage(prompt, 0, 0, 10, 0), 0.01, null, null);

    private static ModelResponse Says(string text, long prompt = 1_000, double cost = 0.02) =>
        new([new TextBlock(text)], StopReason.EndTurn, new TokenUsage(prompt, 0, 0, 10, 0), cost, null, null);

    private static Compactor Compactor(int tailTurns = 1) => new(new CompactionSettings(TailTurns: tailTurns), _ => CallKind.Other);

    private static string FirstTexts(ModelRequest request) =>
        string.Join("|", request.Messages[0].Content.OfType<TextBlock>().Select(t => t.Text.StartsWith(Compaction.Mark, StringComparison.Ordinal) ? "package" : t.Text));

    [Fact]
    public async Task Near_the_window_the_model_writes_notes_and_the_conversation_starts_again_from_them()
    {
        var model = new ScriptedModel(Window, Calls("c1", 10_000), Calls("c2", Start), Says(Notes, cost: 0.005), Says("STATUS: done", 20_000));
        var journal = new Journal();
        var recorded = new List<ChatMessage>();
        IReadOnlyList<ChatMessage>? kept = null;

        var result = await new AgentLoop(model, new Tools(new LookTool()), journal, TimeProvider.System, compactor: Compactor())
            .RunAsync("sys", "task", TestContext.Current.CancellationToken, record: recorded.Add, compacted: c => kept = c);

        Assert.Equal(("STATUS: done", 3), (result.Text, result.Steps));
        Assert.Equal(0.045, result.CostUsd, 9);
        var notesRequest = model.Requests[2];
        Assert.True(notesRequest.NoToolCalls);
        Assert.Equal(Compaction.Instruction, Assert.IsType<TextBlock>(notesRequest.Messages[^1].Content[^1]).Text);
        // The step after: the task and the package, then the last turn (the call of step 2 and its result) verbatim.
        var after = model.Requests[3];
        Assert.False(after.NoToolCalls);
        Assert.Equal("task|package", FirstTexts(after));
        Assert.Contains("YOUR NOTES (written at step 3):\n## Plan", after.Messages[0].Content.OfType<TextBlock>().Last().Text, StringComparison.Ordinal);
        Assert.Equal(3, after.Messages.Count);
        Assert.Equal("c2", Assert.IsType<ToolUseBlock>(Assert.Single(after.Messages[1].Content)).Id);
        // What the receiver keeps is the conversation the next request sends.
        Assert.Equal(after.Messages.Count, kept!.Count);
        Assert.Same(kept[1], after.Messages[1]);
        var compacted = Assert.Single(journal.Events.OfType<ContextCompacted>());
        Assert.Equal((3, Start, 1, "text", 1, 0.005), (compacted.Step, compacted.PromptTokens, compacted.TailTurns, compacted.NotesFrom, compacted.Attempts, compacted.CostUsd));
        // The record keeps what the run said; the compacted conversation goes to its own receiver.
        Assert.DoesNotContain(recorded, r => r.Content.OfType<TextBlock>().Any(t => t.Text.StartsWith(Compaction.Mark, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Below_the_start_or_without_a_window_nothing_is_compacted()
    {
        var below = new ScriptedModel(Window, Calls("c1", Start - 1), Says("STATUS: done"));
        var unknown = new ScriptedModel(0, Calls("c1", 900_000), Says("STATUS: done"));

        await new AgentLoop(below, new Tools(new LookTool()), new Journal(), TimeProvider.System, compactor: Compactor()).RunAsync("sys", "task", TestContext.Current.CancellationToken);
        await new AgentLoop(unknown, new Tools(new LookTool()), new Journal(), TimeProvider.System, compactor: Compactor()).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.DoesNotContain(below.Requests, r => r.NoToolCalls);
        Assert.DoesNotContain(unknown.Requests, r => r.NoToolCalls);
    }

    [Fact]
    public async Task The_projects_smaller_window_starts_a_compaction_where_the_models_would_not()
    {
        // The model's window is ten times larger; the project caps it at 100k, where trims start at 90k. Nothing old is
        // left to trim, so a compaction follows.
        var model = new ScriptedModel(10 * Window, Calls("c1", 90_000), Says(Notes), Says("STATUS: done", 10_000));
        var capped = new ContextTrimmer(new TrimSettings(KeepTokens: 10_000, WindowTokens: Window), _ => true, () => model.WindowTokens);

        await new AgentLoop(model, new Tools(new LookTool()), new Journal(), TimeProvider.System, trimmer: capped, compactor: Compactor())
            .RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.True(model.Requests[1].NoToolCalls);
        Assert.Equal("task|package", FirstTexts(model.Requests[2]));
    }

    [Fact]
    public async Task Trims_come_first_and_a_trim_that_brings_the_prompt_below_the_start_leaves_no_compaction()
    {
        // Trims start at 90k (10k kept below the 100k window) and the old results free about 60k of the 92k.
        var model = new ScriptedModel(Window, Calls("c1", 10_000), Calls("c2", 10_000), Calls("c3", 92_000), Says("STATUS: done"));
        var trimmer = new ContextTrimmer(new TrimSettings(KeepTokens: 10_000), _ => true, () => model.WindowTokens);
        var journal = new Journal();

        await new AgentLoop(model, new Tools(new LookTool()), journal, TimeProvider.System, trimmer: trimmer, compactor: Compactor())
            .RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Contains(journal.Events, e => e is ContextTrimmed { Step: 4 });
        Assert.DoesNotContain(model.Requests, r => r.NoToolCalls);
        Assert.Empty(journal.Events.OfType<ContextCompacted>());
    }

    [Fact]
    public async Task Complete_notes_with_a_call_beside_them_are_taken_and_the_call_is_not_run_while_a_call_alone_is_no_notes()
    {
        var withCall = new ModelResponse([new ThinkingBlock(Notes), new ToolUseBlock("x", "look", [])], StopReason.ToolUse, new TokenUsage(1_000, 0, 0, 10, 0), 0.01, null, null);
        var callAlone = new ModelResponse([new ToolUseBlock("y", "look", [])], StopReason.ToolUse, new TokenUsage(1_000, 0, 0, 10, 0), 0.01, null, null);
        var model = new ScriptedModel(Window, Calls("c1", Start), callAlone, withCall, Says("STATUS: done", 10_000));
        var look = new LookTool();
        var journal = new Journal();

        await new AgentLoop(model, new Tools(look), journal, TimeProvider.System, compactor: Compactor()).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        var compacted = Assert.Single(journal.Events.OfType<ContextCompacted>());
        Assert.Equal((2, "reasoning"), (compacted.Attempts, compacted.NotesFrom));
        Assert.Equal("task|package", FirstTexts(model.Requests[3]));
        // Only the run's own step 1 called the tool; neither notes reply did.
        Assert.Single(journal.Events.OfType<ToolCalled>());
    }

    [Fact]
    public async Task Unusable_notes_are_asked_once_more_and_after_two_failed_compactions_the_run_stops_trying()
    {
        var model = new ScriptedModel(Window, Calls("c1", Start), Says("no notes"), Says("no notes"), Calls("c2", Start), Says("no notes"), Says("no notes"),
            Calls("c3", Start), Says("STATUS: done"));
        var journal = new Journal();

        var result = await new AgentLoop(model, new Tools(new LookTool()), journal, TimeProvider.System, compactor: Compactor()).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal("STATUS: done", result.Text);
        Assert.Equal([false, true, true, false, true, true, false, false], model.Requests.Select(r => r.NoToolCalls));
        var warnings = journal.Events.OfType<RunWarning>().Select(w => w.Text).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains("compaction failed after 2 request(s): no section Plan", warnings[0], StringComparison.Ordinal);
        Assert.EndsWith("no more compactions in this run", warnings[1], StringComparison.Ordinal);
        Assert.Empty(journal.Events.OfType<ContextCompacted>());
        // A failure leaves the conversation as it was: the task is still the first message alone.
        Assert.Equal("task", FirstTexts(model.Requests[3]));
    }

    [Fact]
    public async Task A_compacted_prompt_still_near_the_start_ends_compacting_for_the_run()
    {
        // 68k is four fifths of the 85k start.
        var model = new ScriptedModel(Window, Calls("c1", Start), Says(Notes), Calls("c2", 68_000), Calls("c3", Start), Says("STATUS: done"));
        var journal = new Journal();

        await new AgentLoop(model, new Tools(new LookTool()), journal, TimeProvider.System, compactor: Compactor()).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Single(journal.Events.OfType<ContextCompacted>());
        Assert.Equal(1, model.Requests.Count(r => r.NoToolCalls));
        Assert.Contains(journal.Events, e => e is RunWarning w && w.Text.Contains("the compacted prompt is still 68000 tokens", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_prompt_the_provider_refuses_is_cut_to_fit_then_compacted_before_it_is_sent_again()
    {
        var model = new ScriptedModel(0, Calls("c1", 1_000), Calls("c2", 2_000), Calls("c3", 3_000), Says("unused"), Says(Notes), Says("STATUS: done"));
        model.BeforeRequest = n =>
        {
            if (n == 4)
            {
                throw new ProviderException("p: HTTP 400 maximum context length is 20000 tokens", ProviderFailure.ContextTooLong) { ContextWindow = 20_000 };
            }
        };
        var journal = new Journal();

        var result = await new AgentLoop(model, new Tools(new LookTool()), journal, TimeProvider.System, compactor: Compactor()).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal("STATUS: done", result.Text);
        Assert.True(model.Requests[4].NoToolCalls);
        Assert.Equal("task|package", FirstTexts(model.Requests[5]));
        Assert.Contains(journal.Events, e => e is ContextTrimmed { Step: 4 });
        Assert.Contains(journal.Events, e => e is ContextCompacted { Step: 4 });
    }

    [Fact]
    public async Task The_state_block_ends_with_what_the_harness_knows_besides_the_calls()
    {
        var model = new ScriptedModel(Window, Calls("c1", Start), Says(Notes), Says("STATUS: done", 10_000));
        var compactor = new Compactor(new CompactionSettings(TailTurns: 1), _ => CallKind.Other, () => "tests failing at their last run (1): A.Two\n");
        var journal = new Journal();

        await new AgentLoop(model, new Tools(new LookTool()), journal, TimeProvider.System, compactor: compactor).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        var state = Assert.Single(journal.Events.OfType<ContextCompacted>()).State;
        Assert.StartsWith("STATE (computed by the harness from your calls) after step 1", state, StringComparison.Ordinal);
        Assert.EndsWith("\nfiles read (0): none\ntests failing at their last run (1): A.Two", state, StringComparison.Ordinal);
        Assert.Contains(state, model.Requests[2].Messages[0].Content.OfType<TextBlock>().Last().Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_continued_run_keeps_the_first_task_and_its_own_once_across_compactions()
    {
        List<ChatMessage> history =
        [
            ChatMessage.UserText("first task"),
            new(ChatRole.Assistant, [new TextBlock("STATUS: done")]),
        ];
        var model = new ScriptedModel(Window, Calls("c1", Start), Says(Notes), Calls("c2", 10_000), Calls("c3", Start), Says(Notes), Says("STATUS: done", 10_000));

        await new AgentLoop(model, new Tools(new LookTool()), new Journal(), TimeProvider.System, compactor: Compactor())
            .RunAsync("sys", "go on", TestContext.Current.CancellationToken, history);

        Assert.Equal("first task|go on|package", FirstTexts(model.Requests[2]));
        Assert.Equal("first task|go on|package", FirstTexts(model.Requests[5]));
        Assert.Contains("(compaction 2 of this run)", model.Requests[5].Messages[0].Content.OfType<TextBlock>().Last().Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_task_of_a_run_between_the_first_and_this_one_is_carried_too()
    {
        // The first run's task opens the conversation; the second run's sits in a message the tail will not keep.
        List<ChatMessage> history =
        [
            ChatMessage.UserText("first task"),
            new(ChatRole.Assistant, [new TextBlock("STATUS: done")]),
            ChatMessage.UserText("second task"),
            new(ChatRole.Assistant, [new TextBlock("STATUS: done")]),
        ];
        var compactor = Compactor();
        compactor.Tasked("first task");
        compactor.Tasked("second task");
        var model = new ScriptedModel(Window, Calls("c1", Start), Says(Notes), Says("STATUS: done", 10_000));

        await new AgentLoop(model, new Tools(new LookTool()), new Journal(), TimeProvider.System, compactor: compactor)
            .RunAsync("sys", "third task", TestContext.Current.CancellationToken, history);

        Assert.Equal("first task|second task|third task|package", FirstTexts(model.Requests[2]));
    }
}
