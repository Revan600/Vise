using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Tools.Files;
using Vise.Tools.Sandbox;

namespace Vise.Tools.Edit;

public sealed class WriteTool(WorkspaceSandbox sandbox) : ITool
{
    public ToolSchema Schema { get; } = new(
        "write",
        "Create a file, or replace a whole file, with the given content. For a change inside an existing file use edit.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string"},
              "content":{"type":"string"}},
             "required":["path","content"]}
            """)!);

    public ToolAccess Access => ToolAccess.Write;

    public async Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = sandbox.Resolve(ToolInput.RequiredString(input, "path"));
        var existed = File.Exists(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, ToolInput.String(input, "content") ?? "", cancellationToken);
        return ToolOutcome.Ok($"{(existed ? "replaced" : "created")} {sandbox.Relative(path)}");
    }
}
