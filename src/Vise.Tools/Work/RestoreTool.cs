using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Tools.Work;

public sealed class RestoreTool(IWorkspaceFiles files, IWorkChanges work) : ITool
{
    public ToolSchema Schema { get; } = new(
        "restore",
        "Undo your change to a file: it goes back to what the workspace has, as if you never touched it (a file you created goes away).",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}
            """)!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        return Task.FromResult(work.Restore(path) ? ToolOutcome.Ok($"restored {path}") : ToolOutcome.Error($"{path} has no change of yours to undo"));
    }
}
