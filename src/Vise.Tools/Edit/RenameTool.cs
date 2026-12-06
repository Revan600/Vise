using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Tools.Edit;

public sealed class RenameTool(IWorkspaceFiles files) : ITool
{
    public ToolSchema Schema { get; } = new(
        "rename",
        "Move or rename a file. The target must not exist.",
        (JsonObject)JsonNode.Parse("""{"type":"object","properties":{"from":{"type":"string"},"to":{"type":"string"}},"required":["from","to"]}""")!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var from = files.Normalize(ToolInput.RequiredString(input, "from"));
        var to = files.Normalize(ToolInput.RequiredString(input, "to"));
        if (!files.FileExists(from))
        {
            return Task.FromResult(ToolOutcome.Error($"no file {from}"));
        }

        if (files.FileExists(to))
        {
            return Task.FromResult(ToolOutcome.Error($"{to} already exists"));
        }

        // The source goes first: a file the tools may not remove (a reference tree) leaves no copy behind.
        var content = files.Read(from);
        files.Delete(from);
        try
        {
            files.Write(to, content);
        }
        catch
        {
            files.Write(from, content);
            throw;
        }

        return Task.FromResult(ToolOutcome.Ok($"renamed {from} to {to}" + EditReport.Check(to, TextFiles.Decode(content))));
    }
}
