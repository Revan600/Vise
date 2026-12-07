using System.Diagnostics;
using Vise.Abstractions.Agent;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Events;
using Vise.Abstractions.Models;
using Vise.Abstractions.Tools;
using Vise.Contracts.Events;

namespace Vise.Core.Agent;

/// <summary>
/// Asks the model, runs the tools it calls, and stops at the first reply that calls none - unless that reply reports
/// done (or, with <paramref name="gateEveryAnswer"/>, is any answer) and a gate refuses it: then the refusal goes back to
/// the model and the work goes on. A gate that stops the run ends it blocked.
/// </summary>
/// <param name="reported">
/// Whether an answer is the report the task asks for; one that is not goes back to the model a few times before it is
/// taken as the answer (a reply that is half a call or a thought aloud is no end of the work). Null takes any answer.
/// </param>
/// <param name="compactor">
/// Compacts the conversation near the model's window; the loop shows it every message the run gains, and the caller the
/// messages of earlier runs (the whole log, across their compactions). Without it the trimmer alone keeps the window.
/// </param>
public sealed class AgentLoop(
    IModelClient model, IToolSet tools, IEventSink events, TimeProvider time, IReadOnlyList<IDoneGate>? gates = null, bool gateEveryAnswer = false,
    ContextTrimmer? trimmer = null, BatchNudge? nudge = null, Func<string, bool>? reported = null, Compactor? compactor = null)
{
    // Failed compactions before the run stops trying: each costs a request for notes.
    public const int CompactionFailures = 2;

    public const int EmptyReplyNudges = 2;

    private const string EmptyReplyNudge =
        "Your reply had neither text nor tool calls. Continue the work with your tools, or give the final document.";

    // As many as an empty reply gets: either is a reply that ends nothing yet.
    public const int UnreportedNudges = EmptyReplyNudges;

    private const string UnreportedNudge =
        "Your reply had no tool calls and no report (no STATUS line), so it is not taken as your answer. Continue the work "
        + "with your tools, or give the final report.";

    public const int CutReplyNudges = 3;

    private const string CutReplyNudge =
        "Your reply was cut off at the output limit, so it is not taken as your answer. Go on with tool calls, or give the final "
        + "document again, shorter.";

    public const string InterruptedToolResult = "The earlier run stopped before this tool finished.";

    private readonly ResultMemory memory = new();

    /// <summary>Steps, tokens and cost so far: what a run that ends by an exception still reports.</summary>
    public LoopProgress Progress { get; private set; } = LoopProgress.None;

    /// <param name="history">An earlier conversation of the same work, which the task continues.</param>
    /// <param name="record">Receives every message the conversation gains, the task first, to keep it for a later run.</param>
    /// <param name="shown">Numbered lines the task already shows (read for the agent before its first step).</param>
    /// <param name="compacted">Receives the conversation a compaction made, which replaces the one recorded so far.</param>
    public async Task<AgentResult> RunAsync(
        string system, string task, CancellationToken cancellationToken, IReadOnlyList<ChatMessage>? history = null, Action<ChatMessage>? record = null,
        IReadOnlyList<ShownLines>? shown = null, Action<IReadOnlyList<ChatMessage>>? compacted = null)
    {
        var messages = new List<ChatMessage>(history ?? []);
        void Remember(ChatMessage message)
        {
            record?.Invoke(message);
            compactor?.Seen(message);
        }

        void Keep(ChatMessage message)
        {
            messages.Add(message);
            Remember(message);
        }

        AppendTask(messages, task, Remember);
        var fixedChars = system.Length + tools.Schemas.Sum(s => s.Name.Length + s.Description.Length + s.InputSchema.ToJsonString().Length);
        var promptTokens = history is { Count: > 0 } ? ContextTrimmer.Estimate(messages, fixedChars) : 0;
        var usage = new TokenUsage(0, 0, 0, 0, 0);
        var cost = 0d;
        var nudges = 0;
        var cutReplies = 0;
        var unreported = 0;
        memory.Forget();
        memory.Keep(shown ?? []);

        // The limit is the window the provider named less the room an answer takes; without one, the last prompt that
        // went through (with its answer) is known to fit. Null when the conversation now fits, else why it cannot.
        string? Fit(ProviderException overflow, int step)
        {
            var fitter = trimmer ?? new ContextTrimmer(new TrimSettings(), name => tools.Find(name)?.Access == ToolAccess.Read);
            var limit = overflow.ContextWindow is { } window ? window - model.MaxOutputTokens : promptTokens;
            // The provider counted it over the limit, whatever the estimate of four characters a token says.
            var refused = Math.Max(Math.Max(promptTokens, ContextTrimmer.Estimate(messages, fixedChars)), limit + 1);
            if (limit <= 0 || fitter.Fit(messages, refused, fixedChars, limit, overflow.ContextWindow) is not { } fitted)
            {
                return $"the prompt (about {refused} tokens) is over the model's context window and nothing is left to shrink: {overflow.Message}";
            }

            memory.Forget();
            events.Write(new RunWarning(time.GetUtcNow(), fitted.Note!));
            events.Write(new ContextTrimmed(time.GetUtcNow(), step, fitted.Results, fitted.PromptTokens, fitted.FreedTokens));
            promptTokens = refused - fitted.FreedTokens;
            return null;
        }

        var compactionFailures = 0;
        var compactionOff = false;
        var justCompacted = false;

        // The window the conversation must fit: the smaller of the model's and the trimmer's (which also knows the
        // project's limit and a window a provider named when it refused a prompt); 0 when none is known.
        long Window()
        {
            var own = model.WindowTokens;
            var trimmed = trimmer?.Window() ?? 0;
            return own > 0 && (trimmed <= 0 || own < trimmed) ? own : trimmed;
        }

        // Where a compaction starts: the share of the window its settings give, and never before trims do, since it is the
        // last measure (on a window of 1M, 95% less the answer's room is below where trims start).
        long CompactionStart() => Math.Max(compactor!.Settings.Start(Window(), model.MaxOutputTokens), trimmer?.Start() ?? 0);

        // The task texts a compacted conversation opens with: the first message's, then every run's the compactor knows
        // (earlier runs' from the log, this run's), each once.
        compactor?.Tasked(task);
        List<string> Tasks()
        {
            var tasks = Compaction.Tasks(messages).ToList();
            foreach (var known in compactor!.Tasks)
            {
                if (!tasks.Contains(known, StringComparer.Ordinal))
                {
                    tasks.Add(known);
                }
            }

            return tasks;
        }

        // The model writes its notes and the conversation starts again from them; a failure leaves it as it was.
        async Task CompactAsync(int step)
        {
            var before = promptTokens;
            var outcome = await compactor!.CompactAsync(model, system, tools.Schemas, messages, Tasks(), step, cancellationToken);
            usage = Add(usage, outcome.Usage);
            cost += outcome.CostUsd;
            Progress = Progress with { Usage = usage, CostUsd = cost };
            if (outcome.Conversation is not { } conversation)
            {
                compactionOff = ++compactionFailures >= CompactionFailures;
                events.Write(new RunWarning(time.GetUtcNow(), $"step {step}: compaction failed after {outcome.Attempts} request(s): "
                    + string.Join("; ", outcome.Problems) + (compactionOff ? "; no more compactions in this run" : "")));
                return;
            }

            messages.Clear();
            messages.AddRange(conversation);
            // The old results are gone: a repeated call is answered in full again.
            memory.Forget();
            compacted?.Invoke(conversation);
            promptTokens = ContextTrimmer.Estimate(messages, fixedChars);
            justCompacted = true;
            events.Write(new ContextCompacted(time.GetUtcNow(), step, before, promptTokens, outcome.TailTurns, Compaction.Words(outcome.Notes), outcome.NotesFrom,
                outcome.Attempts, outcome.Usage.Output, outcome.CostUsd, outcome.Notes, outcome.State));
        }

        for (var step = 1; ; step++)
        {
            if (trimmer?.Trim(messages, promptTokens, fixedChars) is { } trimmed)
            {
                if (trimmed.Note is { } note)
                {
                    events.Write(new RunNote(time.GetUtcNow(), note));
                }

                if (trimmed.Results > 0)
                {
                    // Earlier results are stubs now: a repeated call is answered in full again.
                    memory.Forget();
                    events.Write(new ContextTrimmed(time.GetUtcNow(), step, trimmed.Results, trimmed.PromptTokens, trimmed.FreedTokens));
                    promptTokens -= trimmed.FreedTokens;
                }
            }

            // After the trimmer: notes only when what trims leave still fills the window.
            if (compactor is not null && !compactionOff && CompactionStart() is > 0 and var compactAt && promptTokens >= compactAt)
            {
                await CompactAsync(step);
            }

            var watch = Stopwatch.StartNew();
            ModelResponse reply;
            try
            {
                reply = await model.SendAsync(new ModelRequest(system, tools.Schemas, messages), cancellationToken);
            }
            catch (ProviderException e) when (e.Failure == ProviderFailure.ContextTooLong)
            {
                // Over the window: shrink to fit and ask once more; a second refusal, or nothing to shrink, ends the run.
                if (Fit(e, step) is { } refused)
                {
                    return new AgentResult(AgentStatus.Failed, refused, step, usage, cost);
                }

                // It fits again by cutting results; notes keep what the cut lost, when the notes request fits too.
                if (compactor is not null && !compactionOff)
                {
                    await CompactAsync(step);
                }

                try
                {
                    reply = await model.SendAsync(new ModelRequest(system, tools.Schemas, messages), cancellationToken);
                }
                catch (ProviderException again) when (again.Failure == ProviderFailure.ContextTooLong)
                {
                    return new AgentResult(AgentStatus.Failed, $"the prompt is still over the model's context window after shrinking it: {again.Message}", step, usage, cost);
                }
            }

            usage = Add(usage, reply.Usage);
            cost += reply.CostUsd ?? 0;
            Progress = new LoopProgress(step, usage, cost);
            var u = reply.Usage;
            promptTokens = u.Input + u.CacheRead + u.CacheWrite;
            if (justCompacted)
            {
                justCompacted = false;
                // A compacted prompt still near the start of the next compaction would compact again within a few steps.
                var start = CompactionStart();
                if (start > 0 && promptTokens >= start * 4 / 5)
                {
                    compactionOff = true;
                    events.Write(new RunWarning(time.GetUtcNow(), $"step {step}: the compacted prompt is still {promptTokens} tokens, near the {start} "
                        + "that start a compaction; no more compactions in this run"));
                }
            }

            events.Write(new ModelResponded(time.GetUtcNow(), step, u.Input, u.CacheRead, u.CacheWrite, u.Output, u.Reasoning,
                reply.CostUsd, reply.ServedBy, reply.GenerationId, watch.ElapsedMilliseconds, reply.PlanUsedUsd));
            Keep(new ChatMessage(ChatRole.Assistant, reply.Content));

            var calls = reply.Content.OfType<ToolUseBlock>().ToList();
            if (calls.Count > 0)
            {
                Keep(new ChatMessage(ChatRole.User, await RunToolsAsync(step, calls, cancellationToken)));
                continue;
            }

            var text = string.Concat(reply.Content.OfType<TextBlock>().Select(t => t.Text)).Trim();
            if (reply.StopReason == StopReason.MaxTokens)
            {
                if (++cutReplies > CutReplyNudges)
                {
                    return new AgentResult(AgentStatus.Failed, "the model's replies were cut off at the output limit", step, usage, cost);
                }

                events.Write(new RunWarning(time.GetUtcNow(), $"reply cut off at the output limit ({u.Output} tokens), sent back"));
                Keep(ChatMessage.UserText(CutReplyNudge));
                continue;
            }

            if (text.Length > 0)
            {
                if (reported is not null && !gateEveryAnswer && !reported(text) && ++unreported <= UnreportedNudges)
                {
                    events.Write(new RunWarning(time.GetUtcNow(), $"reply without tool calls or a report ({unreported} of {UnreportedNudges}), sent back"));
                    Keep(ChatMessage.UserText(UnreportedNudge));
                    continue;
                }

                events.Write(new FinalAnswer(time.GetUtcNow(), text));
                if (gateEveryAnswer || FinalReport.Status(text) == ReportStatus.Done)
                {
                    var (refusal, stop) = await GatesAsync(text, cancellationToken);
                    if (stop is not null)
                    {
                        return new AgentResult(AgentStatus.Blocked, $"{text}\n\n{stop}", step, usage, cost);
                    }

                    if (refusal is not null)
                    {
                        Keep(ChatMessage.UserText(refusal));
                        continue;
                    }
                }

                return new AgentResult(AgentStatus.Ok, text, step, usage, cost);
            }

            if (++nudges > EmptyReplyNudges)
            {
                return new AgentResult(AgentStatus.Failed, "the model gave empty replies", step, usage, cost);
            }

            events.Write(new RunWarning(time.GetUtcNow(), "empty reply, nudged"));
            Keep(ChatMessage.UserText(EmptyReplyNudge));
        }
    }

    // The first gate that refuses the report decides; its feedback is what the agent reads next, or what ends the run.
    private async Task<(string? Refusal, string? Stop)> GatesAsync(string report, CancellationToken cancellationToken)
    {
        foreach (var gate in gates ?? [])
        {
            var verdict = await gate.CheckAsync(report, cancellationToken);
            events.Write(new GateChecked(time.GetUtcNow(), gate.Name, verdict.Passed, verdict.Feedback));
            if (verdict.Stops)
            {
                return (null, $"STOPPED BY {gate.Name}:\n{verdict.Feedback}");
            }

            if (!verdict.Passed)
            {
                return ($"Your report is not accepted yet ({gate.Name}).\n{verdict.Feedback}", null);
            }
        }

        return (null, null);
    }

    private static void AppendTask(List<ChatMessage> messages, string task, Action<ChatMessage> record)
    {
        if (messages.Count > 0 && messages[^1].Role == ChatRole.User)
        {
            var addition = ChatMessage.UserText(task);
            messages[^1] = new ChatMessage(ChatRole.User, [.. messages[^1].Content, .. addition.Content]);
            record(addition);
            return;
        }

        var blocks = new List<ContentBlock>();
        if (messages.Count > 0 && messages[^1].Role == ChatRole.Assistant)
        {
            foreach (var call in messages[^1].Content.OfType<ToolUseBlock>())
            {
                blocks.Add(new ToolResultBlock(call.Id, InterruptedToolResult, IsError: true));
            }
        }

        blocks.Add(new TextBlock(task));
        var opening = new ChatMessage(ChatRole.User, blocks);
        messages.Add(opening);
        record(opening);
    }

    private async Task<List<ContentBlock>> RunToolsAsync(int step, List<ToolUseBlock> calls, CancellationToken cancellationToken)
    {
        var results = new List<ContentBlock>(calls.Count);
        foreach (var call in calls)
        {
            var input = call.Input.ToJsonString();
            events.Write(new ToolCalled(time.GetUtcNow(), step, call.Name, input));
            trimmer?.Called(call);
            var readOnly = tools.Find(call.Name)?.Access == ToolAccess.Read;
            // Every call runs: what it returns, not what it asked, says whether it repeats what is above.
            var outcome = await InvokeAsync(call, step, cancellationToken);
            if (readOnly && memory.Repeat(call.Name, outcome) is { } pointer)
            {
                outcome = ToolOutcome.Ok(pointer);
            }
            else
            {
                var cut = ToolResults.Cap(outcome.Content);
                // A cut result shows less than it says: it is not remembered.
                if (readOnly && cut.Length == outcome.Content.Length)
                {
                    memory.Remember(call.Name, outcome);
                }

                outcome = outcome with { Content = cut };
            }
            events.Write(new ToolReturned(time.GetUtcNow(), step, call.Name, outcome.IsError, outcome.Content.Length));
            results.Add(new ToolResultBlock(call.Id, outcome.Content, outcome.IsError));
        }

        // One lookup or edit a step, again: the result ends with the one call that would have done both steps.
        if (nudge?.After([.. calls.Select((c, i) => (c.Name, c.Input, !((ToolResultBlock)results[i]).IsError))]) is { } reminder)
        {
            var first = (ToolResultBlock)results[0];
            results[0] = first with { Content = first.Content + reminder };
            events.Write(new RunNote(time.GetUtcNow(), $"step {step}: reminded to batch {calls[0].Name} calls"));
        }

        return results;
    }

    private async Task<ToolOutcome> InvokeAsync(ToolUseBlock call, int step, CancellationToken cancellationToken)
    {
        if (tools.Find(call.Name) is not { } tool)
        {
            return ToolOutcome.Error($"no tool '{call.Name}'; available: {string.Join(", ", tools.Schemas.Select(s => s.Name))}");
        }

        try
        {
            return await tool.InvokeAsync(call.Input, cancellationToken);
        }
        catch (ToolInputException e)
        {
            return ToolOutcome.Error(e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A tool's failure is the model's to see and work around, not the end of the run; the journal keeps its kind.
            events.Write(new RunWarning(time.GetUtcNow(), $"step {step}: {call.Name} failed with {e.GetType().Name}: {e.Message}"));
            return ToolOutcome.Error($"{call.Name} failed: {e.Message}");
        }
    }

    private static TokenUsage Add(TokenUsage a, TokenUsage b) =>
        new(a.Input + b.Input, a.CacheRead + b.CacheRead, a.CacheWrite + b.CacheWrite, a.Output + b.Output, a.Reasoning + b.Reasoning);
}

/// <summary>How far a loop got: model steps, tokens and cost.</summary>
public sealed record LoopProgress(int Steps, TokenUsage Usage, double CostUsd)
{
    public static LoopProgress None { get; } = new(0, new TokenUsage(0, 0, 0, 0, 0), 0);
}
