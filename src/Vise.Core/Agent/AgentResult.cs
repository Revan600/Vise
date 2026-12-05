using Vise.Abstractions.Models;

namespace Vise.Core.Agent;

public enum AgentStatus
{
    Ok,
    Failed,
}

public sealed record AgentResult(AgentStatus Status, string Text, int Steps, TokenUsage Usage, double CostUsd);
