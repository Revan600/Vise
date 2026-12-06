using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Tools.Files;

namespace Vise.Tools.Edit;

public sealed class WriteTool(IWorkspaceFiles files, SourceText? decoder = null) : ITool
{
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;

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
        var content = ToolInput.String(input, "content") ?? "";
        try
        {
            // A replaced file keeps its encoding and byte order mark; a new one is UTF-8.
            files.Write(path, existed ? SourceText.Encode(content, text.DecodeText(files.Read(path))) : SourceText.Utf8(content));
        }
        catch (EncodingMismatchException e)
        {
            return Task.FromResult(ToolOutcome.Error($"{path} was not changed: {e.Message}"));
        }

        return Task.FromResult(ToolOutcome.Ok($"{(existed ? "replaced" : "created")} {path}"));
    }
}
