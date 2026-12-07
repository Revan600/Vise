using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;

namespace Vise.Testing.Gates;

/// <summary>
/// A tool that writes files, whose answer says when the change it made turns an assertion of the base tests into its
/// opposite: the agent weighs the inversion then, before it builds on it, instead of when the test-changes gate sends
/// its done report back.
/// </summary>
public sealed class FlipNoticeTool(ITool inner, AssertionChanges assertions) : ITool
{
    public ToolSchema Schema => inner.Schema;

    public ToolAccess Access => inner.Access;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var outcome = await inner.InvokeAsync(input, cancellationToken);
        if (outcome.IsError || assertions.NewFlips() is not { Count: > 0 } flips)
        {
            return outcome;
        }

        return outcome with { Content = outcome.Content + Notice(flips), LinesOnly = false };
    }

    public static string Notice(IReadOnlyList<string> flips) =>
        $"\n\nNOTE: this change inverts {flips.Count} assertion(s) of the base tests; they now expect the opposite:\n  "
        + string.Join("\n  ", flips) + "\n"
        + "An existing expectation states what the project wants. Keep an inversion only if the brief or a cause you found (with its "
        + "source) says the old expectation is the bug, and quote that sentence or source for it under " + TestChangesGate.Section
        + " in your report; otherwise restore the assertion and change the code instead.";
}
