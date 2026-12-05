using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Tools.Files;
using Vise.Tools.Sandbox;

namespace Vise.Tools.Edit;

public sealed class DeleteTool(WorkspaceSandbox sandbox) : ITool
{
    public ToolSchema Schema { get; } = new(
        "delete",
        "Delete a file.",
        (JsonObject)JsonNode.Parse("""{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}""")!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = sandbox.Resolve(ToolInput.RequiredString(input, "path"));
        if (!File.Exists(path))
        {
            return Task.FromResult(ToolOutcome.Error($"no file {sandbox.Relative(path)}"));
        }

        File.Delete(path);
        return Task.FromResult(ToolOutcome.Ok($"deleted {sandbox.Relative(path)}"));
    }
}
