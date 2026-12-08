using System.Text.Json.Nodes;
using Vise.Abstractions.Agent;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Events;
using Vise.Abstractions.Models;
using Vise.Abstractions.Tools;
using Vise.Contracts.Events;
using Vise.Core.Agent;

namespace Vise.Core.Tests;

public class AgentLoopTests
{
    private sealed class ScriptedModel(params ModelResponse[] replies) : IModelClient
    {
        public List<ModelRequest> Requests { get; } = [];

        /// <summary>Runs as a request comes in, with its number from 1: lets a test change the world between steps.</summary>
        public Action<int>? BeforeRequest { get; set; }

        public string Provider => "scripted";

        public string Model => "m";

        public Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request with { Messages = [.. request.Messages] });
            BeforeRequest?.Invoke(Requests.Count);
            return Task.FromResult(replies[Math.Min(Requests.Count - 1, replies.Length - 1)]);
        }
    }

    private sealed class EchoTool : ITool
    {
        public ToolSchema Schema { get; } = new("echo", "Echo.", []);

        public ToolAccess Access => ToolAccess.Read;

        public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken) =>
            input["fail"] is not null ? throw new ToolInputException("bad input") : Task.FromResult(ToolOutcome.Ok("echoed"));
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

    private static readonly TokenUsage OneToken = new(1, 0, 0, 1, 0);

    private static ModelResponse Calls(params ToolUseBlock[] calls) => new(calls, StopReason.ToolUse, OneToken, 0.01, null, null);

    private static ModelResponse Says(string text) => new([new TextBlock(text)], StopReason.EndTurn, OneToken, 0.02, null, null);

    private static ModelResponse Empty() => new([], StopReason.EndTurn, OneToken, 0, null, null);

    [Fact]
    public async Task Runs_the_called_tool_and_returns_the_final_text()
    {
        var model = new ScriptedModel(Calls(new ToolUseBlock("c1", "echo", [])), Says("answer"));
        var journal = new Journal();

        var result = await new AgentLoop(model, new Tools(new EchoTool()), journal, TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal(AgentStatus.Ok, result.Status);
        Assert.Equal("answer", result.Text);
        Assert.Equal(2, result.Steps);
        Assert.Equal(0.03, result.CostUsd, 9);
        var toolResult = Assert.IsType<ToolResultBlock>(model.Requests[1].Messages[^1].Content.Single());
        Assert.Equal(("c1", "echoed", false), (toolResult.ToolUseId, toolResult.Content, toolResult.IsError));
        Assert.Contains(journal.Events, e => e is FinalAnswer { Text: "answer" });
    }

    // Three reads of 20,000 characters (about 5,000 tokens each), then the provider refuses the prompt as over a window
    // of 9,000 tokens once (or every time from then on).
    private static (ScriptedModel Model, Tools Tools) Overflowing(bool every = false)
    {
        var model = new ScriptedModel(
            Calls(new ToolUseBlock("c1", "look", [])), Calls(new ToolUseBlock("c2", "look", [])), Calls(new ToolUseBlock("c3", "look", [])),
            Says("STATUS: done"), Says("STATUS: done"));
        model.BeforeRequest = n =>
        {
            if (n == 4 || (every && n > 4))
            {
                throw new ProviderException("p: HTTP 400 maximum context length is 9000 tokens", ProviderFailure.ContextTooLong) { ContextWindow = 9_000 };
            }
        };
        // Each read answers differently, so none is a repeat the loop would point back to.
        var reads = 0;
        return (model, new Tools(new ScriptedTool("look", ToolAccess.Read, _ => new string((char)('a' + reads++), 20_000))));
    }

    [Fact]
    public async Task A_prompt_over_the_window_is_shrunk_to_fit_and_sent_once_more()
    {
        var (model, tools) = Overflowing();
        var journal = new Journal();

        var result = await new AgentLoop(model, tools, journal, TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal((AgentStatus.Ok, "STATUS: done"), (result.Status, result.Text));
        var retried = model.Requests[4].Messages;
        Assert.StartsWith("[result elided", retried.SelectMany(m => m.Content).OfType<ToolResultBlock>().First().Content, StringComparison.Ordinal);
        Assert.Equal(new string('c', 20_000), retried.SelectMany(m => m.Content).OfType<ToolResultBlock>().Last().Content);
        Assert.Contains(journal.Events, e => e is RunWarning w && w.Text.StartsWith("the prompt was over the context window of 9000 tokens", StringComparison.Ordinal));
        Assert.Contains(journal.Events, e => e is ContextTrimmed { Step: 4 });
    }

    [Fact]
    public async Task A_prompt_still_over_the_window_after_shrinking_ends_the_run_with_the_reason()
    {
        var (model, tools) = Overflowing(every: true);

        var result = await new AgentLoop(model, tools, new Journal(), TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal(AgentStatus.Failed, result.Status);
        Assert.StartsWith("the prompt is still over the model's context window after shrinking it", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_first_prompt_over_the_window_has_nothing_to_shrink()
    {
        var model = new ScriptedModel(Says("STATUS: done"));
        model.BeforeRequest = _ => throw new ProviderException("p: HTTP 413 context length exceeded", ProviderFailure.ContextTooLong);

        var result = await new AgentLoop(model, new Tools(new EchoTool()), new Journal(), TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal(AgentStatus.Failed, result.Status);
        Assert.Contains("nothing is left to shrink", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_without_a_report_goes_back_until_the_report_comes()
    {
        var model = new ScriptedModel(Says("let me edit the trip"), Calls(new ToolUseBlock("c1", "echo", [])), Says("STATUS: done"));
        var journal = new Journal();

        var result = await new AgentLoop(model, new Tools(new EchoTool()), journal, TimeProvider.System, reported: FinalReport.Check)
            .RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal("STATUS: done", result.Text);
        Assert.Equal(3, result.Steps);
        Assert.StartsWith("Your reply had no tool calls and no report", Assert.IsType<TextBlock>(model.Requests[1].Messages[^1].Content.Single()).Text);
        Assert.Single(journal.Events.OfType<FinalAnswer>());
    }

    [Fact]
    public async Task A_thought_copied_into_the_text_is_no_research_document()
    {
        // An upstream that ended a turn with its reasoning repeated as the text and no call (finish_reason stop).
        const string Thought = "Let me grep for where a computed property value is produced.";
        const string Document = "# Fractions are cut at computed time\n\n## Answer\nThe value is an int.";
        var model = new ScriptedModel(
            new ModelResponse([new ThinkingBlock(Thought), new TextBlock(Thought)], StopReason.EndTurn, OneToken, 0.02, null, null),
            Calls(new ToolUseBlock("c1", "echo", [])),
            Says(Document));

        var result = await new AgentLoop(model, new Tools(new EchoTool()), new Journal(), TimeProvider.System, reported: ResearchDocument.Check)
            .RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal((AgentStatus.Ok, Document, 3), (result.Status, result.Text, result.Steps));
        Assert.Equal(ResearchDocument.Check.Nudge, Assert.IsType<TextBlock>(model.Requests[1].Messages[^1].Content.Single()).Text);
    }

    [Fact]
    public async Task An_answer_still_without_a_report_after_the_nudges_is_taken_and_without_the_rule_at_once()
    {
        var held = new ScriptedModel(Says("thinking aloud"));
        var free = new ScriptedModel(Says("thinking aloud"));

        var nudged = await new AgentLoop(held, new Tools(new EchoTool()), new Journal(), TimeProvider.System, reported: new ReportCheck(_ => false, "not yet"))
            .RunAsync("sys", "task", TestContext.Current.CancellationToken);
        var plain = await new AgentLoop(free, new Tools(new EchoTool()), new Journal(), TimeProvider.System)
            .RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal((AgentStatus.Ok, "thinking aloud", AgentLoop.UnreportedNudges + 1), (nudged.Status, nudged.Text, nudged.Steps));
        Assert.Equal(1, plain.Steps);
    }

    [Fact]
    public async Task An_unknown_tool_and_bad_input_come_back_as_tool_errors()
    {
        var model = new ScriptedModel(
            Calls(new ToolUseBlock("c1", "nope", []), new ToolUseBlock("c2", "echo", new JsonObject { ["fail"] = true })),
            Says("done"));

        await new AgentLoop(model, new Tools(new EchoTool()), new Journal(), TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        var results = model.Requests[1].Messages[^1].Content.Cast<ToolResultBlock>().ToList();
        Assert.All(results, r => Assert.True(r.IsError));
        Assert.Contains("no tool 'nope'", results[0].Content);
        Assert.Equal("bad input", results[1].Content);
    }

    private sealed class ScriptedTool(string name, ToolAccess access, Func<JsonObject, string> answer) : ITool
    {
        public int Calls { get; private set; }

        public ToolSchema Schema { get; } = new(name, name, []);

        public ToolAccess Access => access;

        public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(ToolOutcome.Ok(answer(input)));
        }
    }

    private static List<ToolResultBlock> Results(ScriptedModel model, int request) => [.. model.Requests[request].Messages[^1].Content.Cast<ToolResultBlock>()];

    [Fact]
    public async Task A_lookup_that_returns_the_same_again_is_a_pointer_and_one_that_returns_more_is_not()
    {
        var answers = new Queue<string>(["content " + new string('x', 100), "content " + new string('x', 100), "changed under the work " + new string('y', 100)]);
        var read = new ScriptedTool("look", ToolAccess.Read, _ => answers.Dequeue());
        var write = new ScriptedTool("change", ToolAccess.Write, _ => "changed");
        var model = new ScriptedModel(
            Calls(new ToolUseBlock("1", "look", new JsonObject { ["path"] = "a" })),
            Calls(new ToolUseBlock("2", "change", []), new ToolUseBlock("3", "look", new JsonObject { ["path"] = "a" })),
            Calls(new ToolUseBlock("4", "look", new JsonObject { ["path"] = "a" })),
            Says("done"));

        await new AgentLoop(model, new Tools(read, write), new Journal(), TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        // A write does not make the same answer new; a lookup whose answer changed (the live folder moved) is no repeat.
        Assert.Equal(["changed", "Nothing new: an earlier look call above returned exactly this."], Results(model, 2).Select(r => r.Content));
        Assert.StartsWith("changed under the work", Assert.Single(Results(model, 3)).Content);
        Assert.Equal(3, read.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_the_context_is_trimmed_a_repeated_lookup_is_answered_in_full(bool trims)
    {
        var read = new ScriptedTool("look", ToolAccess.Read, input => $"{input["path"]} " + new string('x', 6000));
        var model = new ScriptedModel(
            Calls(new ToolUseBlock("1", "look", new JsonObject { ["path"] = "a" })),
            new ModelResponse([new ToolUseBlock("2", "look", new JsonObject { ["path"] = "b" })], StopReason.ToolUse, new TokenUsage(5000, 0, 0, 1, 0), 0.01, null, null),
            Calls(new ToolUseBlock("3", "look", new JsonObject { ["path"] = "a" })),
            Says("done"));
        var journal = new Journal();
        // The second reply's 5000 prompt tokens reach a 6000 window less the 1000 kept.
        var trimmer = trims ? new ContextTrimmer(new TrimSettings(KeepTokens: 1000, WindowTokens: 6000), _ => true) : null;

        await new AgentLoop(model, new Tools(read), journal, TimeProvider.System, trimmer: trimmer).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        // Trimmed, the first answer is a stub above: a pointer to it would point at nothing.
        Assert.Equal(trims, journal.Events.Any(e => e is ContextTrimmed));
        Assert.Equal(trims, Assert.Single(Results(model, 3)).Content.StartsWith("a xxx", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_short_answer_is_never_a_pointer_and_an_error_never_repeats()
    {
        var read = new ScriptedTool("look", ToolAccess.Read, _ => "no matches");
        var model = new ScriptedModel(
            Calls(new ToolUseBlock("1", "look", [])),
            Calls(new ToolUseBlock("2", "look", [])),
            Says("done"));

        await new AgentLoop(model, new Tools(read), new Journal(), TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal("no matches", Assert.Single(Results(model, 2)).Content);
    }

    // Shows the numbered lines it is asked for from a file it holds.
    private sealed class LinesTool(Dictionary<int, string> file) : ITool
    {
        public ToolSchema Schema { get; } = new("read", "read", []);

        public ToolAccess Access => ToolAccess.Read;

        public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
        {
            var (from, to) = (input["from"]!.GetValue<int>(), input["to"]!.GetValue<int>());
            var lines = Enumerable.Range(from, to - from + 1).Select(n => file[n]).ToList();
            var note = input["note"]?.GetValue<string>();
            return Task.FromResult(ToolOutcome.Ok(string.Concat(lines.Select((l, i) => $"{from + i}\t{l}\n")) + (note ?? "")) with
            {
                Lines = [new ShownLines("a.cs", from, lines)],
                LinesOnly = note is null,
            });
        }
    }

    private static ToolUseBlock Read(string id, int from, int to) => new(id, "read", new JsonObject { ["from"] = from, ["to"] = to });

    [Fact]
    public async Task Lines_shown_before_with_the_same_text_are_a_pointer_and_lines_that_changed_are_shown_again()
    {
        var file = Enumerable.Range(1, 20).ToDictionary(n => n, n => $"line {n} of a file, long enough for a pointer to be shorter");
        var model = new ScriptedModel(
            Calls(Read("1", 1, 10)),
            Calls(Read("2", 3, 5), Read("3", 8, 12)),
            Calls(Read("4", 3, 5)),
            Says("done"));
        var tools = new Tools(new LinesTool(file));
        var loop = new AgentLoop(model, tools, new Journal(), TimeProvider.System);

        model.BeforeRequest = (request) => { if (request == 3) { file[4] = "line 4 edited"; } };
        await loop.RunAsync("sys", "task", TestContext.Current.CancellationToken);

        var second = Results(model, 2);
        Assert.Equal("Nothing new: a.cs lines 3-5 are above already with this same text.", second[0].Content);
        Assert.StartsWith("8\tline 8", second[1].Content);
        Assert.Contains("4\tline 4 edited", Assert.Single(Results(model, 3)).Content);
    }

    [Fact]
    public async Task Lines_shorter_than_a_pointer_to_them_are_shown_again()
    {
        var file = new Dictionary<int, string> { [1] = "x", [2] = "line two of a file long enough for a pointer to be shorter than it is" };
        var model = new ScriptedModel(Calls(Read("1", 1, 2)), Calls(Read("2", 1, 1), Read("3", 2, 2)), Says("done"));

        await new AgentLoop(model, new Tools(new LinesTool(file)), new Journal(), TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal(["1\tx\n", "Nothing new: a.cs lines 2-2 are above already with this same text."], Results(model, 2).Select(r => r.Content));
    }

    [Fact]
    public async Task Lines_shown_before_with_something_else_to_say_are_not_a_pointer()
    {
        var file = Enumerable.Range(1, 20).ToDictionary(n => n, n => $"line {n} of a file, long enough for a pointer to be shorter");
        var model = new ScriptedModel(
            Calls(Read("1", 1, 10)),
            Calls(new ToolUseBlock("2", "read", new JsonObject { ["from"] = 3, ["to"] = 5, ["note"] = "no file missing.cs" })),
            Says("done"));

        await new AgentLoop(model, new Tools(new LinesTool(file)), new Journal(), TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.EndsWith("no file missing.cs", Assert.Single(Results(model, 2)).Content);
    }

    [Fact]
    public async Task Lines_the_task_shows_already_are_a_pointer_from_the_first_step()
    {
        var file = Enumerable.Range(1, 20).ToDictionary(n => n, n => $"line {n} of a file, long enough for a pointer to be shorter");
        var model = new ScriptedModel(Calls(Read("1", 5, 7), Read("2", 15, 16)), Says("done"));

        await new AgentLoop(model, new Tools(new LinesTool(file)), new Journal(), TimeProvider.System).RunAsync("sys", "task with lines 1-10",
            TestContext.Current.CancellationToken, shown: [new ShownLines("a.cs", 1, [.. Enumerable.Range(1, 10).Select(n => $"line {n} of a file, long enough for a pointer to be shorter")])]);

        var results = Results(model, 1);
        Assert.Equal("Nothing new: a.cs lines 5-7 are above already with this same text.", results[0].Content);
        Assert.StartsWith("15\tline 15", results[1].Content);
    }

    [Fact]
    public void A_cut_outline_goes_on_after_the_start_of_its_last_definition_and_a_huge_number_is_no_line()
    {
        var outline = "1-5000 class Big\n" + string.Concat(Enumerable.Range(2, 3000).Select(n => $"{n}-{n} method Big.M{n}\n"));
        var huge = new string('9', 30) + "\t" + new string('x', ToolResults.MaxChars + 10);

        var cutOutline = ToolResults.Cap(outline);
        var cutHuge = ToolResults.Cap(huge);

        var last = cutOutline.Split('\n')[^2];
        var start = int.Parse(last[..last.IndexOf('-', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture);
        Assert.EndsWith($"call again with start_line {start + 1}]", cutOutline);
        Assert.EndsWith("narrow the range, path or pattern]", cutHuge);
    }

    [Fact]
    public async Task A_long_result_is_cut_at_a_line_and_says_where_to_go_on()
    {
        var lines = string.Concat(Enumerable.Range(1, 5000).Select(n => $"{n}\t{new string('x', 20)}\n"));
        var model = new ScriptedModel(Calls(new ToolUseBlock("1", "read", [])), Says("done"));

        await new AgentLoop(model, new Tools(new ScriptedTool("read", ToolAccess.Read, _ => lines)), new Journal(), TimeProvider.System)
            .RunAsync("sys", "task", TestContext.Current.CancellationToken);

        var content = Results(model, 1).Single().Content;
        Assert.True(content.Length < ToolResults.MaxChars + 200);
        var shown = content.Split('\n')[^2];
        var next = int.Parse(shown[..shown.IndexOf('\t', StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture) + 1;
        Assert.EndsWith($"more chars; the rest starts at line {next}: call again with start_line {next}]", content);
    }

    [Fact]
    public async Task A_tool_that_throws_answers_with_an_error_and_the_run_goes_on()
    {
        var broken = new ScriptedTool("history", ToolAccess.Read, _ => throw new InvalidOperationException("git said no"));
        var model = new ScriptedModel(Calls(new ToolUseBlock("1", "history", [])), Says("done"));
        var journal = new Journal();

        var result = await new AgentLoop(model, new Tools(broken), journal, TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal(AgentStatus.Ok, result.Status);
        var error = Results(model, 1).Single();
        Assert.True(error.IsError);
        Assert.Equal("history failed: git said no", error.Content);
        Assert.Contains(journal.Events, e => e is RunWarning w && w.Text.Contains("InvalidOperationException", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_steps_of_one_read_each_end_with_the_one_call_that_does_both()
    {
        var read = new ScriptedTool("read", ToolAccess.Read, _ => "text");
        var model = new ScriptedModel(
            Calls(new ToolUseBlock("1", "read", new JsonObject { ["path"] = "a.cs" })),
            Calls(new ToolUseBlock("2", "read", new JsonObject { ["path"] = "a.cs", ["start_line"] = 40 })),
            Calls(new ToolUseBlock("3", "read", new JsonObject { ["path"] = "b.cs" })),
            Calls(new ToolUseBlock("4", "read", new JsonObject { ["path"] = "c.cs", ["more"] = new JsonArray(new JsonObject { ["path"] = "d.cs" }) })),
            Says("done"));
        var nudge = new BatchNudge([new Batchable("read", "more", ["path", "start_line", "end_line"], 8, ReadsOn: true)]);

        await new AgentLoop(model, new Tools(read), new Journal(), TimeProvider.System, nudge: nudge).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal("text", Results(model, 2).Single().Content);
        Assert.Equal("text\n[2 steps in a row with one read each. One call does both: read {\"path\":\"a.cs\",\"start_line\":40,\"more\":[{\"path\":\"b.cs\"}]} "
            + "(up to 8 in one call). Every step sends the whole conversation again, so when you already know several targets, put them all in one call.]",
            Results(model, 3).Single().Content);
        Assert.Equal("text", Results(model, 4).Single().Content);
    }

    [Fact]
    public async Task A_reply_cut_at_the_output_limit_is_not_the_answer()
    {
        var cut = new ModelResponse([new TextBlock("STATUS: done\nSUMMARY: the change is")], StopReason.MaxTokens, OneToken, 0.01, null, null);
        var model = new ScriptedModel(cut, Says("the whole answer"));
        var gate = new Gate(true);

        var result = await new AgentLoop(model, new Tools(), new Journal(), TimeProvider.System, [gate]).RunAsync("sys", "task", TestContext.Current.CancellationToken);
        var always = await new AgentLoop(new ScriptedModel(cut), new Tools(), new Journal(), TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal(("the whole answer", 0), (result.Text, gate.Checks));
        Assert.Contains("cut off at the output limit", Assert.IsType<TextBlock>(model.Requests[1].Messages[^1].Content.Single()).Text);
        Assert.Equal(AgentStatus.Failed, always.Status);
        Assert.Equal(AgentLoop.CutReplyNudges + 1, always.Steps);
    }

    [Fact]
    public async Task Empty_replies_are_nudged_then_the_run_fails()
    {
        var model = new ScriptedModel(Empty());

        var result = await new AgentLoop(model, new Tools(), new Journal(), TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal(AgentStatus.Failed, result.Status);
        Assert.Equal(AgentLoop.EmptyReplyNudges + 1, model.Requests.Count);
    }

    private sealed class Gate(params bool[] verdicts) : IDoneGate
    {
        public int Checks { get; private set; }

        public string Name => "test-gate";

        public Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken) =>
            Task.FromResult(verdicts[Checks++] ? GateVerdict.Pass("ok") : GateVerdict.Refuse("tests fail"));
    }

    [Fact]
    public async Task A_refused_done_goes_back_to_the_model_until_a_gate_accepts_it()
    {
        var model = new ScriptedModel(Says("STATUS: done"), Says("fixed\nSTATUS: done"));
        var gate = new Gate(false, true);

        var result = await new AgentLoop(model, new Tools(), new Journal(), TimeProvider.System, [gate]).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal("fixed\nSTATUS: done", result.Text);
        Assert.Equal(2, gate.Checks);
        Assert.Contains("tests fail", ((TextBlock)model.Requests[1].Messages[^1].Content[0]).Text);
    }

    [Fact]
    public async Task A_blocked_report_is_not_gated()
    {
        var gate = new Gate();

        var result = await new AgentLoop(new ScriptedModel(Says("STATUS: blocked")), new Tools(), new Journal(), TimeProvider.System, [gate])
            .RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal("STATUS: blocked", result.Text);
        Assert.Equal(0, gate.Checks);
    }

    [Fact]
    public async Task Resuming_after_interrupted_tool_calls_closes_each_call_before_the_task()
    {
        ChatMessage[] history =
        [
            ChatMessage.UserText("initial"),
            new(ChatRole.Assistant,
            [
                new ToolUseBlock("c1", "run_tests", []),
                new ToolUseBlock("c2", "read", new JsonObject { ["path"] = "a.cs" }),
            ]),
        ];
        var recorded = new List<ChatMessage>();
        var model = new ScriptedModel(Says("done"));

        await new AgentLoop(model, new Tools(), new Journal(), TimeProvider.System)
            .RunAsync("sys", "continue please", TestContext.Current.CancellationToken, history, recorded.Add);

        var sent = model.Requests[0].Messages;
        Assert.Equal(3, sent.Count);
        Assert.Equal(ChatRole.User, sent[2].Role);
        Assert.Equal(3, sent[2].Content.Count);
        var r1 = Assert.IsType<ToolResultBlock>(sent[2].Content[0]);
        var r2 = Assert.IsType<ToolResultBlock>(sent[2].Content[1]);
        var text = Assert.IsType<TextBlock>(sent[2].Content[2]);
        Assert.Equal(("c1", true, AgentLoop.InterruptedToolResult), (r1.ToolUseId, r1.IsError, r1.Content));
        Assert.Equal(("c2", true, AgentLoop.InterruptedToolResult), (r2.ToolUseId, r2.IsError, r2.Content));
        Assert.Equal("continue please", text.Text);
        Assert.Equal(sent[2], recorded[0]);
    }

    [Fact]
    public async Task Resuming_after_a_trailing_user_message_merges_the_new_task_without_repeating_user_role()
    {
        ChatMessage[] history =
        [
            ChatMessage.UserText("initial"),
            new(ChatRole.Assistant, [new ToolUseBlock("c1", "read", [])]),
            new(ChatRole.User, [new ToolResultBlock("c1", "body", IsError: false)]),
        ];
        var model = new ScriptedModel(Says("done"));

        await new AgentLoop(model, new Tools(), new Journal(), TimeProvider.System)
            .RunAsync("sys", "keep going", TestContext.Current.CancellationToken, history);

        var sent = model.Requests[0].Messages;
        Assert.Equal(3, sent.Count);
        Assert.Equal(ChatRole.User, sent[2].Role);
        Assert.Equal("body", Assert.IsType<ToolResultBlock>(sent[2].Content[0]).Content);
        Assert.Equal("keep going", Assert.IsType<TextBlock>(sent[2].Content[1]).Text);
    }

    [Fact]
    public async Task What_a_reply_took_from_a_plan_goes_into_the_journal_apart_from_money()
    {
        var model = new ScriptedModel(new ModelResponse([new TextBlock("answer")], StopReason.EndTurn, OneToken, null, null, null, PlanUsedUsd: 0.003));
        var journal = new Journal();

        var result = await new AgentLoop(model, new Tools(new EchoTool()), journal, TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        var response = Assert.Single(journal.Events.OfType<ModelResponded>());
        Assert.Equal((0.003, null), (response.PlanUsedUsd, response.CostUsd));
        Assert.Equal(0, result.CostUsd);
    }
}
