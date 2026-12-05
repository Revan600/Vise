using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Tools.Edit;

public sealed class WriteTool(IWorkspaceFiles files) : ITool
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

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        var existed = files.FileExists(path);
        files.Write(path, TextFiles.Encode(ToolInput.String(input, "content") ?? ""));
        return Task.FromResult(ToolOutcome.Ok($"{(existed ? "replaced" : "created")} {path}"));
    }
}
