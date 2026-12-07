using System.Text.Json.Serialization;

namespace Vise.Contracts.Events;

/// <summary>
/// One line of a run's event journal (<c>.vise/sessions/&lt;zone&gt;/&lt;stamp&gt;.jsonl</c>, a reviewer's under
/// <c>review/round-&lt;n&gt;</c>). External readers (the dashboard) check <see cref="SchemaVersion"/> in the <c>session</c>
/// event. A new event type leaves the version as it is - readers skip types they do not know; a changed field raises it.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SessionStarted), "session")]
[JsonDerivedType(typeof(ModelResponded), "response")]
[JsonDerivedType(typeof(ToolCalled), "tool_call")]
[JsonDerivedType(typeof(ToolReturned), "tool_result")]
[JsonDerivedType(typeof(RunWarning), "warning")]
[JsonDerivedType(typeof(RunNote), "note")]
[JsonDerivedType(typeof(FinalAnswer), "final")]
[JsonDerivedType(typeof(GateChecked), "gate")]
[JsonDerivedType(typeof(RunnerEnd), "runner_end")]
[JsonDerivedType(typeof(CodeIndexReady), "code_index")]
[JsonDerivedType(typeof(PromptFiles), "prompt_files")]
[JsonDerivedType(typeof(SeatTaken), "seat")]
[JsonDerivedType(typeof(SeatWaiting), "seat_wait")]
[JsonDerivedType(typeof(SeatReleased), "seat_free")]
[JsonDerivedType(typeof(ProviderSwitched), "provider_switch")]
[JsonDerivedType(typeof(ContextTrimmed), "context_trim")]
[JsonDerivedType(typeof(ContextCompacted), "context_compact")]
public abstract record RunEvent(DateTimeOffset Ts)
{
    public const int SchemaVersion = 1;
}

public sealed record SessionStarted(DateTimeOffset Ts, int Schema, string Zone, string Mode, string Provider, string Model)
    : RunEvent(Ts);

public sealed record ModelResponded(
    DateTimeOffset Ts,
    int Step,
    long InputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    long OutputTokens,
    long ReasoningTokens,
    double? CostUsd,
    string? ServedBy,
    string? GenerationId,
    long ModelMs,
    double? PlanUsedUsd = null) : RunEvent(Ts);

public sealed record ToolCalled(DateTimeOffset Ts, int Step, string Tool, string Input) : RunEvent(Ts);

public sealed record ToolReturned(DateTimeOffset Ts, int Step, string Tool, bool IsError, int Chars) : RunEvent(Ts);

public sealed record RunWarning(DateTimeOffset Ts, string Text) : RunEvent(Ts);

/// <summary>Something the run did that is worth knowing and is not a problem (a refreshed routing order).</summary>
public sealed record RunNote(DateTimeOffset Ts, string Text) : RunEvent(Ts);

/// <summary>What a part of the prompt (<c>system</c>, <c>brief</c>) was built from, so runs on different prompt versions can be told apart.</summary>
public sealed record PromptFiles(DateTimeOffset Ts, string Part, IReadOnlyList<PromptFile> Files) : RunEvent(Ts);

/// <param name="Path">A file, or <c>core:&lt;mode&gt;</c> for a prompt built into Vise.</param>
public sealed record PromptFile(string Path, string Hash, long Bytes);

/// <param name="Source"><c>cache</c>, <c>built</c>, or <c>waited</c> when another run was building it.</param>
/// <param name="Tree"><c>workspace</c>, or the name of a reference tree.</param>
public sealed record CodeIndexReady(DateTimeOffset Ts, string Source, int Files, int Reused, int Parsed, long Ms, long WaitedMs, string Tree = "workspace")
    : RunEvent(Ts);

public sealed record FinalAnswer(DateTimeOffset Ts, string Text) : RunEvent(Ts);

public sealed record GateChecked(DateTimeOffset Ts, string Gate, bool Passed, string Feedback) : RunEvent(Ts);

public sealed record RunnerEnd(DateTimeOffset Ts, string Status, long WallMs, double CostUsd) : RunEvent(Ts);

/// <param name="Seat">The seat's number, or -1 for a provider without a limit of runs at once.</param>
public sealed record SeatTaken(DateTimeOffset Ts, string Provider, int Seat, long WaitedMs) : RunEvent(Ts);

/// <summary>The run gave its seat back while it does not talk to the model (its gates); the next request takes one again.</summary>
public sealed record SeatReleased(DateTimeOffset Ts, string Provider, int Seat) : RunEvent(Ts);

/// <summary>All seats of the provider are taken by other runs; said again every minute of the wait.</summary>
public sealed record SeatWaiting(DateTimeOffset Ts, string Provider, int Seats, long WaitedMs) : RunEvent(Ts);

/// <param name="Step">The step whose request moved, or 0 when the run moved before its first request.</param>
public sealed record ProviderSwitched(DateTimeOffset Ts, int Step, string From, string To, string Model, string Reason) : RunEvent(Ts);

/// <summary>Old tool results became stubs before the request of <paramref name="Step"/>.</summary>
/// <param name="PromptTokens">The last prompt's size, which reached the trigger.</param>
/// <param name="FreedTokens">About how many tokens the next prompt is smaller.</param>
public sealed record ContextTrimmed(DateTimeOffset Ts, int Step, int Results, long PromptTokens, long FreedTokens) : RunEvent(Ts);

/// <summary>
/// The conversation was compacted before the request of <paramref name="Step"/>: the task, the state block, the model's
/// notes and its last turns replaced it. The notes request is not a step; its cost is in <paramref name="CostUsd"/> and
/// in the run's total.
/// </summary>
/// <param name="PromptTokens">The last prompt's size, which reached the start of a compaction.</param>
/// <param name="TokensAfter">About how many tokens the compacted conversation takes.</param>
/// <param name="NotesFrom">Where the notes came from: "text", or "reasoning" when the answer had none.</param>
/// <param name="Attempts">Requests for notes made (a reply without usable notes is asked again once).</param>
public sealed record ContextCompacted(
    DateTimeOffset Ts,
    int Step,
    long PromptTokens,
    long TokensAfter,
    int TailTurns,
    int NotesWords,
    string NotesFrom,
    int Attempts,
    long OutputTokens,
    double CostUsd,
    string Notes,
    string State) : RunEvent(Ts);
