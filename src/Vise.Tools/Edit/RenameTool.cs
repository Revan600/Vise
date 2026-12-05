using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Tools.Files;
using Vise.Tools.Sandbox;

namespace Vise.Tools.Edit;

public sealed class RenameTool(WorkspaceSandbox sandbox) : ITool
{
    public ToolSchema Schema { get; } = new(
        "rename",
        "Move or rename a file. The target must not exist.",
        (JsonObject)JsonNode.Parse("""{"type":"object","properties":{"from":{"type":"string"},"to":{"type":"string"}},"required":["from","to"]}""")!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var from = sandbox.Resolve(ToolInput.RequiredString(input, "from"));
        var to = sandbox.Resolve(ToolInput.RequiredString(input, "to"));
        if (!File.Exists(from))
        {
            return Task.FromResult(ToolOutcome.Error($"no file {sandbox.Relative(from)}"));
        }

        if (File.Exists(to))
        {
            return Task.FromResult(ToolOutcome.Error($"{sandbox.Relative(to)} already exists"));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to);
        return Task.FromResult(ToolOutcome.Ok($"renamed {sandbox.Relative(from)} to {sandbox.Relative(to)}"));
    }
}
