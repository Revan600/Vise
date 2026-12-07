using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Abstractions.Tools;

namespace Vise.Core.Agent;

/// <param name="TailTurns">The model turns kept verbatim after the notes.</param>
/// <param name="TailTokens">The most the kept turns may take; fewer turns are kept past it (at least one).</param>
/// <param name="WindowShare">
/// A compaction starts when the prompt and the room for an answer fill this share of the window, and trims have not
/// kept it below: it is the last measure before the window, not the way a long run stays small. Earlier, at the window
/// less 30k of room for a step's growth, it cost more than trims: in an A/B of 2026-12-07 at a 160k window two runs with
/// trims ended ok at $0.106 and $0.129, while two with compactions every 10 to 20 steps had cost $0.18 and $0.20 and
/// were still going (each compaction re-read what the old turns held, and its notes took 22 to 60 seconds).
/// </param>
/// <param name="KeepReasoning">Carry the kept turns' reasoning; without it they go on as text and calls only.</param>
public sealed record CompactionSettings(int TailTurns = 4, long TailTokens = 30_000, double WindowShare = 0.95, bool KeepReasoning = false)
{
    /// <summary>The prompt at which a compaction starts in a window with this room for an answer; 0 without a window.</summary>
    public long Start(long windowTokens, long maxOutputTokens) =>
        windowTokens > 0 ? Math.Max(0, (long)(windowTokens * WindowShare) - maxOutputTokens) : 0;
}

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
            // A call is never run: the notes are the answer. Some servers call anyway, whatever tool_choice says (Z.ai's GLM
            // wrote complete notes in its reasoning and then called read, 2026-12-07): complete notes still count.
            if (reply.Content.OfType<ToolUseBlock>().Select(u => u.Name).ToList() is { Count: > 0 } called)
            {
                found.Add(Compaction.CalledPrefix + string.Join(", ", called));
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
