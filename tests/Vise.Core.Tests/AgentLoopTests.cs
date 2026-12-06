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

        public string Provider => "scripted";

        public string Model => "m";

        public Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request with { Messages = [.. request.Messages] });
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
    public async Task A_repeated_lookup_is_answered_by_reference_until_something_writes()
    {
        var read = new ScriptedTool("look", ToolAccess.Read, _ => "content");
        var write = new ScriptedTool("change", ToolAccess.Write, _ => "changed");
        var model = new ScriptedModel(
            Calls(new ToolUseBlock("1", "look", new JsonObject { ["path"] = "a" })),
            Calls(new ToolUseBlock("2", "look", new JsonObject { ["path"] = "a" }), new ToolUseBlock("3", "look", new JsonObject { ["path"] = "b" })),
            Calls(new ToolUseBlock("4", "change", []), new ToolUseBlock("5", "look", new JsonObject { ["path"] = "a" })),
            Says("done"));

        await new AgentLoop(model, new Tools(read, write), new Journal(), TimeProvider.System).RunAsync("sys", "task", TestContext.Current.CancellationToken);

        Assert.Equal([ToolResults.Repeated, "content"], Results(model, 2).Select(r => r.Content));
        Assert.Equal(["changed", "content"], Results(model, 3).Select(r => r.Content));
        Assert.Equal(3, read.Calls);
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
}
