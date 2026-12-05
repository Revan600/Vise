namespace Vise.Abstractions.Agent;

/// <param name="Feedback">What the agent is told when the gate refuses; a short note when it passes.</param>
public sealed record GateVerdict(bool Passed, string Feedback)
{
    public static GateVerdict Pass(string note) => new(true, note);

    public static GateVerdict Refuse(string feedback) => new(false, feedback);
}

/// <summary>A check an implementer's "done" must pass; a refusal goes back to the agent, who goes on working.</summary>
public interface IDoneGate
{
    string Name { get; }

    Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken);
}
