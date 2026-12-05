using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Tools.Work;

public sealed class ChangesTool(IWorkChanges work) : ITool
{
    public const int MaxChars = 60_000;

    public ToolSchema Schema { get; } = new(
        "changes",
        "Show your work: the unified diff of the working copy against the base, for every changed file or one path.",
        (JsonObject)JsonNode.Parse("""{"type":"object","properties":{"path":{"type":"string"}}}""")!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var diff = work.Diff(ToolInput.String(input, "path"));
        if (diff.Length == 0)
        {
            return Task.FromResult(ToolOutcome.Ok("no changes against the base"));
        }

        return Task.FromResult(ToolOutcome.Ok(diff.Length <= MaxChars
            ? diff
            : diff[..MaxChars] + $"\n[diff cut at {MaxChars} of {diff.Length} characters; ask for one path]"));
    }
}
