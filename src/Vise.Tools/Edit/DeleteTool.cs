using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Tools.Edit;

public sealed class DeleteTool(IWorkspaceFiles files) : ITool
{
    public ToolSchema Schema { get; } = new(
        "delete",
        "Delete a file.",
        (JsonObject)JsonNode.Parse("""{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}""")!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        if (!files.FileExists(path))
        {
            return Task.FromResult(ToolOutcome.Error($"no file {path}"));
        }

        files.Delete(path);
        return Task.FromResult(ToolOutcome.Ok($"deleted {path}"));
    }
}
