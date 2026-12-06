using Vise.Abstractions.Models;

namespace Vise.Core.Agent;

public enum AgentStatus
{
    Ok,
    Failed,

    /// <summary>A gate stopped the run: the work cannot be accepted as it is, and going on would not change that.</summary>
    Blocked,
}

public sealed record AgentResult(AgentStatus Status, string Text, int Steps, TokenUsage Usage, double CostUsd);
