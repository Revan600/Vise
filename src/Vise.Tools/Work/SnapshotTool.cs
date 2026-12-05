using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Tools.Work;

public sealed class SnapshotTool(IWorkChanges work) : ITool
{
    public ToolSchema Schema { get; } = new(
        "snapshot",
        "Record the working copy as one step of your work, with a short message saying what the step does. It becomes one commit.",
        (JsonObject)JsonNode.Parse("""{"type":"object","properties":{"message":{"type":"string"}},"required":["message"]}""")!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = work.Snapshot(ToolInput.RequiredString(input, "message"));
            return Task.FromResult(ToolOutcome.Ok($"snapshot {snapshot.Id}: {string.Join(", ", snapshot.ChangedFiles)}"));
        }
        catch (InvalidOperationException e)
        {
            return Task.FromResult(ToolOutcome.Error(e.Message));
        }
    }
}
