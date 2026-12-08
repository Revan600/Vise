namespace Vise.Core.Agent;

/// <summary>
/// The answer a mode asks for: whether a reply is it, and what the model is told when a reply that calls no tool is not
/// (a reply that is half a call or a thought aloud is no end of the work).
/// </summary>
public sealed record ReportCheck(Func<string, bool> Fits, string Nudge);
