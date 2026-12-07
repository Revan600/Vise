using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Abstractions.Tools;

namespace Vise.Core.Agent;

/// <param name="TailTurns">The model turns kept verbatim after the notes.</param>
/// <param name="TailTokens">The most the kept turns may take; fewer turns are kept past it (at least one).</param>
/// <param name="ReserveTokens">
/// Room left for one step's growth below the window less the answer's room: a compaction starts when the prompt reaches
/// it. The largest one-step growth over 2,075 recorded steps was 28k tokens, the 99th percentile 14k.
/// </param>
/// <param name="KeepReasoning">Carry the kept turns' reasoning; without it they go on as text and calls only.</param>
public sealed record CompactionSettings(int TailTurns = 4, long TailTokens = 30_000, long ReserveTokens = 30_000, bool KeepReasoning = false);

/// <summary>What one compaction did: the new conversation, or why there is none.</summary>
/// <param name="Conversation">The compacted conversation; null when the notes were not usable.</param>
public sealed record CompactionOutcome(
    List<ChatMessage>? Conversation, string Notes, string NotesFrom, int Attempts, IReadOnlyList<string> Problems, TokenUsage Usage, double CostUsd,
    int TailTurns, string State);

/// <summary>
/// Compacts a conversation near the model's window (see <see cref="Compaction"/>): asks for notes with no tool calls, at
/// most twice while they are unusable, and rebuilds the conversation from the task, its state block, the notes and the
/// last turns. It sees every message of the run, so its state block also lists what earlier compactions dropped.
/// </summary>
/// <param name="harness">What the harness knows apart from the calls (the work against its base, the tests failing now), added to the state block.</param>
public sealed class Compactor(CompactionSettings settings, Func<string, CallKind> kind, Func<string?>? harness = null)
{
    public const int Attempts = 2;

    private readonly CompactionLedger ledger = new(kind);

    public CompactionSettings Settings { get; } = settings;

    private readonly List<string> tasks = [];

    /// <summary>Compactions made so far in this run.</summary>
    public int Count { get; private set; }

    /// <summary>The tasks of the work's runs, in order, that a compacted conversation opens with.</summary>
    public IReadOnlyList<string> Tasks => tasks;

    /// <summary>A task of the work: an earlier run's (from the log) or this run's.</summary>
    public void Tasked(string task)
    {
        if (!tasks.Contains(task, StringComparer.Ordinal))
        {
            tasks.Add(task);
        }
    }

    /// <summary>A message the run's conversation gained (or had before this run): its calls go into the state block.</summary>
    public void Seen(ChatMessage message) => ledger.Add(message);

    public void Seen(IEnumerable<ChatMessage> messages) => ledger.AddRange(messages);

    /// <summary>Whether the prompt is close enough to the window to compact before the next request; never without a window.</summary>
    public bool Due(long promptTokens, long windowTokens, long maxOutputTokens) =>
        windowTokens > 0 && promptTokens > 0 && promptTokens >= windowTokens - maxOutputTokens - Settings.ReserveTokens;

    /// <param name="tasks">The task texts the compacted conversation opens with.</param>
    public async Task<CompactionOutcome> CompactAsync(
        IModelClient model, string system, IReadOnlyList<ToolSchema> tools, IReadOnlyList<ChatMessage> messages, IReadOnlyList<string> tasks, int step,
        CancellationToken cancellationToken)
    {
        var usage = new TokenUsage(0, 0, 0, 0, 0);
        var cost = 0d;
        var notes = "";
        var source = "none";
        IReadOnlyList<string> problems = ["not asked"];
        var request = new ModelRequest(system, tools, Compaction.WithInstruction(messages), NoToolCalls: true);
        var attempts = 0;
        while (attempts < Attempts && problems.Any(p => !Compaction.Soft(p)))
        {
            attempts++;
            ModelResponse reply;
            try
            {
                reply = await model.SendAsync(request, cancellationToken);
            }
            catch (ProviderException e)
            {
                problems = [$"the request failed: {e.Message}"];
                continue;
            }

            usage = new TokenUsage(usage.Input + reply.Usage.Input, usage.CacheRead + reply.Usage.CacheRead, usage.CacheWrite + reply.Usage.CacheWrite,
                usage.Output + reply.Usage.Output, usage.Reasoning + reply.Usage.Reasoning);
            cost += reply.CostUsd ?? 0;
            (notes, source) = Compaction.PickNotes(
                string.Concat(reply.Content.OfType<TextBlock>().Select(t => t.Text)), string.Concat(reply.Content.OfType<ThinkingBlock>().Select(t => t.Text)));
            List<string> found = [.. Compaction.Problems(notes)];
            // A call is not run: the notes are the answer, and a reply that calls instead has none.
            if (reply.Content.OfType<ToolUseBlock>().Select(u => u.Name).ToList() is { Count: > 0 } called)
            {
                found.Add("called " + string.Join(", ", called));
            }

            problems = found;
        }

        var state = harness?.Invoke() is { Length: > 0 } known ? $"{ledger.Block()}\n{known.TrimEnd()}" : ledger.Block();
        var tail = Compaction.TailStart(messages, Settings.TailTurns, Settings.TailTokens * ContextTrimmer.CharsPerToken);
        if (problems.Any(p => !Compaction.Soft(p)) || tail < 0)
        {
            return new CompactionOutcome(null, notes, source, attempts, tail < 0 ? [.. problems, "no model turn to keep"] : problems, usage, cost, 0, state);
        }

        var turns = messages.Skip(tail).Count(m => m.Role == ChatRole.Assistant);
        Count++;
        var package = Compaction.Package(step, Count, state, notes, turns);
        return new CompactionOutcome(Compaction.Rebuild(tasks, package, messages, tail, Settings.KeepReasoning), notes, source, attempts, problems, usage, cost,
            turns, state);
    }
}
