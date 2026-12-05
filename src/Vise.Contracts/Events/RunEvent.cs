using System.Text.Json.Serialization;

namespace Vise.Contracts.Events;

/// <summary>One line of a run's event journal. External readers (the dashboard) check <see cref="SchemaVersion"/>.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SessionStarted), "session")]
[JsonDerivedType(typeof(ModelResponded), "response")]
[JsonDerivedType(typeof(ToolCalled), "tool_call")]
[JsonDerivedType(typeof(ToolReturned), "tool_result")]
[JsonDerivedType(typeof(RunWarning), "warning")]
[JsonDerivedType(typeof(FinalAnswer), "final")]
[JsonDerivedType(typeof(GateChecked), "gate")]
[JsonDerivedType(typeof(RunnerEnd), "runner_end")]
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
    long ModelMs) : RunEvent(Ts);

public sealed record ToolCalled(DateTimeOffset Ts, int Step, string Tool, string Input) : RunEvent(Ts);

public sealed record ToolReturned(DateTimeOffset Ts, int Step, string Tool, bool IsError, int Chars) : RunEvent(Ts);

public sealed record RunWarning(DateTimeOffset Ts, string Text) : RunEvent(Ts);

public sealed record FinalAnswer(DateTimeOffset Ts, string Text) : RunEvent(Ts);

public sealed record GateChecked(DateTimeOffset Ts, string Gate, bool Passed, string Feedback) : RunEvent(Ts);

public sealed record RunnerEnd(DateTimeOffset Ts, string Status, long WallMs, double CostUsd) : RunEvent(Ts);
